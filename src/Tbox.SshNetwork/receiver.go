package main

import (
	"bufio"
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"io"
	"net"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/pkg/sftp"
	"golang.org/x/crypto/ssh"
)

// The desktop validates the overlay peer and the live device grant before
// starting one receiver. Only the parent writes the first line. Thereafter the
// pipes carry the SSH wire protocol, never configuration or console messages.
type receiverConfig struct {
	Account, Login, PublicKey, HostKeyPath string
}

const maxReceiverHeader = 8192

var (
	loginPattern = regexp.MustCompile("^[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}$")
	errReceiver  = errors.New("SSH receiver denied")
)

func readReceiverHeader(r *bufio.Reader) (receiverConfig, error) {
	var cfg receiverConfig
	line, err := r.ReadSlice('\n')
	if err != nil || len(line) > maxReceiverHeader {
		return cfg, errReceiver
	}
	dec := json.NewDecoder(bytes.NewReader(line))
	dec.DisallowUnknownFields()
	if dec.Decode(&cfg) != nil || dec.Decode(new(any)) != io.EOF ||
		cfg.Account == "" || !loginPattern.MatchString(cfg.Login) ||
		strings.EqualFold(cfg.Login, "root") || strings.EqualFold(cfg.Login, "administrator") ||
		cfg.Login == "0" || !filepath.IsAbs(cfg.HostKeyPath) || cfg.PublicKey == "" {
		return receiverConfig{}, errReceiver
	}
	return cfg, nil
}

func (cfg receiverConfig) serverConfig(host ssh.Signer) (*ssh.ServerConfig, error) {
	allowed, _, _, _, err := ssh.ParseAuthorizedKey([]byte(cfg.PublicKey))
	if err != nil || allowed.Type() != ssh.KeyAlgoED25519 ||
		string(ssh.MarshalAuthorizedKey(allowed)) != cfg.PublicKey+"\n" ||
		host == nil || host.PublicKey().Type() != ssh.KeyAlgoED25519 {
		return nil, errReceiver
	}
	server := &ssh.ServerConfig{
		MaxAuthTries:            3,
		PublicKeyAuthAlgorithms: []string{ssh.KeyAlgoED25519},
		PublicKeyCallback: func(meta ssh.ConnMetadata, key ssh.PublicKey) (*ssh.Permissions, error) {
			if meta.User() != cfg.Login || !bytes.Equal(allowed.Marshal(), key.Marshal()) {
				return nil, errReceiver
			}
			return &ssh.Permissions{}, nil
		},
	}
	server.AddHostKey(host)
	return server, nil
}

type terminalSize struct{ Width, Height uint32 }

func (s terminalSize) valid() bool {
	return s.Width > 0 && s.Width <= 4096 && s.Height > 0 && s.Height <= 4096 && s.Width*s.Height <= 1<<20
}

type shellRunner func(context.Context, ssh.Channel, string, terminalSize, <-chan terminalSize) (uint32, error)

type receiver struct {
	config *ssh.ServerConfig
	home   string
	shell  shellRunner
}

// Pump both directions independently. Closing either pipe tears down the
// authenticated connection and all its sessions, even during key exchange.
func (r receiver) pipes(in io.Reader, out io.Writer) bool {
	wire, peer := net.Pipe()
	defer peer.Close()
	go func() {
		io.Copy(peer, in)
		peer.Close()
	}()
	go func() {
		io.Copy(out, peer)
		peer.Close()
	}()
	return r.serve(wire)
}

func (r receiver) serve(wire net.Conn) bool {
	defer wire.Close()
	if wire.SetDeadline(time.Now().Add(15*time.Second)) != nil {
		return false
	}
	// NewServerConn verifies the signature after the public key offer. No
	// process, forwarding channel or file request is started before it returns.
	conn, incoming, requests, err := ssh.NewServerConn(wire, r.config)
	if err != nil {
		return false
	}
	defer conn.Close()
	if wire.SetDeadline(time.Time{}) != nil {
		return false
	}
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	go ssh.DiscardRequests(requests) // no reverse forwarding or global actions
	slots := make(chan struct{}, 32)
	var workers sync.WaitGroup
	for ch := range incoming {
		select {
		case slots <- struct{}{}:
			workers.Go(func() {
				defer func() { <-slots }()
				switch ch.ChannelType() {
				case "session":
					r.session(ctx, ch)
				case "direct-tcpip":
					forwardLocal(ctx, ch)
				default:
					ch.Reject(ssh.UnknownChannelType, "unsupported channel")
				}
			})
		default:
			ch.Reject(ssh.ResourceShortage, "channel limit")
		}
	}
	cancel()
	workers.Wait()
	return true
}

func (r receiver) session(ctx context.Context, incoming ssh.NewChannel) {
	if len(incoming.ExtraData()) != 0 {
		incoming.Reject(ssh.Prohibited, "invalid session")
		return
	}
	ch, requests, err := incoming.Accept()
	if err != nil {
		return
	}
	ctx, cancel := context.WithCancel(ctx)
	var done chan uint32
	defer func() {
		cancel()
		ch.Close()
		if done != nil {
			<-done
		}
	}()
	var pty terminalSize
	resizes := make(chan terminalSize, 1)
	for {
		select {
		case <-ctx.Done():
			return
		case status := <-done:
			done = nil
			ch.SendRequest("exit-status", false, ssh.Marshal(struct{ Status uint32 }{status}))
			ch.CloseWrite()
			return
		case req, ok := <-requests:
			if !ok {
				return
			}
			accepted := false
			switch req.Type {
			case "pty-req":
				var v struct {
					Term                            string
					Width, Height, PixelsX, PixelsY uint32
					Modes                           string
				}
				if done == nil && !pty.valid() && ssh.Unmarshal(req.Payload, &v) == nil {
					size := terminalSize{v.Width, v.Height}
					if size.valid() {
						pty, accepted = size, true
					}
				}
			case "window-change":
				var v struct{ Width, Height, PixelsX, PixelsY uint32 }
				if pty.valid() && ssh.Unmarshal(req.Payload, &v) == nil {
					size := terminalSize{v.Width, v.Height}
					if size.valid() {
						pty, accepted = size, true
						if done != nil {
							// Keep the most recent dimensions without blocking SSH.
							select {
							case <-resizes:
							default:
							}
							resizes <- size
						}
					}
				}
			case "shell", "exec", "subsystem":
				var arg struct{ Value string }
				switch req.Type {
				case "shell":
					accepted = len(req.Payload) == 0
				case "exec":
					accepted = ssh.Unmarshal(req.Payload, &arg) == nil && len(arg.Value) > 0 &&
						len(arg.Value) <= 32767 && !strings.ContainsRune(arg.Value, 0)
				case "subsystem":
					accepted = !pty.valid() && ssh.Unmarshal(req.Payload, &arg) == nil && arg.Value == "sftp"
				}
				if done == nil && accepted {
					if req.Reply(true, nil) != nil {
						return
					}
					done = make(chan uint32, 1)
					go func(size terminalSize, exit chan<- uint32) {
						var status uint32
						var err error
						if req.Type == "subsystem" {
							err = r.serveFiles(ch)
						} else {
							status, err = r.shell(ctx, ch, arg.Value, size, resizes)
						}
						if err != nil {
							status = 255
						}
						exit <- status
					}(pty, done)
					continue
				}
				accepted = false
			}
			if req.Reply(accepted, nil) != nil {
				return
			}
		}
	}
}

func (r receiver) serveFiles(ch ssh.Channel) error {
	server, err := sftp.NewServer(ch, sftp.WithServerWorkingDirectory(filepath.ToSlash(r.home)))
	if err != nil {
		return err
	}
	return server.Serve()
}

func forwardLocal(ctx context.Context, incoming ssh.NewChannel) {
	var target struct {
		Host       string
		Port       uint32
		Origin     string
		OriginPort uint32
	}
	if ssh.Unmarshal(incoming.ExtraData(), &target) != nil || target.Port == 0 || target.Port > 65535 {
		incoming.Reject(ssh.Prohibited, "invalid destination")
		return
	}
	// Never use DNS, a proxy or the client-provided origin to select a host.
	switch target.Host {
	case "localhost":
		target.Host = "127.0.0.1"
	case "127.0.0.1", "::1":
	default:
		incoming.Reject(ssh.Prohibited, "only loopback forwarding is allowed")
		return
	}
	addr := net.JoinHostPort(target.Host, strconv.Itoa(int(target.Port)))
	dialer := net.Dialer{Timeout: 5 * time.Second}
	dst, err := dialer.DialContext(ctx, "tcp", addr)
	if err != nil {
		incoming.Reject(ssh.ConnectionFailed, "local connection failed")
		return
	}
	defer dst.Close()
	ch, requests, err := incoming.Accept()
	if err != nil {
		return
	}
	defer ch.Close()
	go func() {
		ssh.DiscardRequests(requests)
		dst.Close()
	}()
	go func() {
		io.Copy(dst, ch)
		dst.(*net.TCPConn).CloseWrite()
	}()
	io.Copy(ch, dst)
	ch.CloseWrite()
}
