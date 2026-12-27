package main

import (
	"bufio"
	"bytes"
	"context"
	"crypto/ed25519"
	"crypto/rand"
	"encoding/json"
	"errors"
	"io"
	"net"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/pkg/sftp"
	"golang.org/x/crypto/ssh"
)

func fixtureKey(t *testing.T) (ssh.Signer, ed25519.PrivateKey) {
	t.Helper()
	_, private, err := ed25519.GenerateKey(rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	key, err := ssh.NewSignerFromKey(private)
	if err != nil {
		t.Fatal(err)
	}
	return key, private
}

func fixturePublic(key ssh.Signer) string {
	return strings.TrimSuffix(string(ssh.MarshalAuthorizedKey(key.PublicKey())), "\n")
}

// Each connection has fresh keys and a private in-memory duplex stream. No
// system SSH config, account credentials, agent or external service is used.
func receiverClient(t *testing.T, serve func(io.Reader, io.Writer) bool, header []byte,
	login string, host, client ssh.Signer, accepted bool) *ssh.Client {
	t.Helper()
	peer, stream := net.Pipe()
	completed := make(chan bool, 1)
	go func() {
		defer stream.Close()
		completed <- serve(stream, stream)
	}()
	peer.SetDeadline(time.Now().Add(15 * time.Second))
	t.Cleanup(func() {
		peer.Close()
		select {
		case ok := <-completed:
			if ok != accepted {
				t.Errorf("unexpected receiver authentication result: %v", ok)
			}
		case <-time.After(5 * time.Second):
			t.Error("receiver did not stop after pipe closure")
		}
	})
	if len(header) > 0 {
		if _, err := peer.Write(header); err != nil {
			t.Fatal(err)
		}
	}
	conn, channels, reqs, err := ssh.NewClientConn(peer, "test.invalid:22", &ssh.ClientConfig{
		User: login, HostKeyCallback: ssh.FixedHostKey(host.PublicKey()), Auth: []ssh.AuthMethod{ssh.PublicKeys(client)},
	})
	if !accepted {
		if err == nil {
			conn.Close()
			t.Fatal("unexpected SSH access")
		}
		return nil
	}
	if err != nil {
		t.Fatal(err)
	}
	c := ssh.NewClient(conn, channels, reqs)
	t.Cleanup(func() { c.Close() })
	return c
}

func fixtureReceiver(t *testing.T, shell shellRunner) (*ssh.Client, string) {
	t.Helper()
	host, _ := fixtureKey(t)
	key, _ := fixtureKey(t)
	cfg := receiverConfig{Login: "test-user", PublicKey: fixturePublic(key)}
	server, err := cfg.serverConfig(host)
	if err != nil {
		t.Fatal(err)
	}
	r := receiver{config: server, home: t.TempDir(), shell: shell}
	return receiverClient(t, r.pipes, nil, cfg.Login, host, key, true), r.home
}

func TestReceiverHeaderAndPublicKey(t *testing.T) {
	host, _ := fixtureKey(t)
	key, _ := fixtureKey(t)
	cfg := receiverConfig{Account: "test-sid", Login: "test-user", PublicKey: fixturePublic(key), HostKeyPath: filepath.Join(t.TempDir(), "host")}
	header, _ := json.Marshal(cfg)
	reader := bufio.NewReaderSize(strings.NewReader(string(header)+"\r\nSSH-2.0-Client\r\n"), maxReceiverHeader)
	got, err := readReceiverHeader(reader)
	if err != nil || got != cfg {
		t.Fatal("valid header not recognized")
	}
	tail, _ := io.ReadAll(reader)
	if string(tail) != "SSH-2.0-Client\r\n" {
		t.Fatal("SSH bytes consumed with header")
	}
	for _, line := range []string{string(header), string(header) + " true\n", "{}\n",
		strings.Repeat(" ", maxReceiverHeader) + string(header) + "\n",
		strings.Replace(string(header), "test-user", "root", 1) + "\n"} {
		if _, err := readReceiverHeader(bufio.NewReaderSize(strings.NewReader(line), maxReceiverHeader)); err == nil {
			t.Fatal("invalid receiver header accepted")
		}
	}
	for _, value := range []string{"bad", "command=whoami " + cfg.PublicKey,
		cfg.PublicKey + " comment", cfg.PublicKey + "\n" + cfg.PublicKey} {
		bad := cfg
		bad.PublicKey = value
		if _, err := bad.serverConfig(host); err == nil {
			t.Fatal("noncanonical key accepted")
		}
	}
}

func TestReceiverRejectsWrongKeyAccountAndHost(t *testing.T) {
	host, _ := fixtureKey(t)
	client, _ := fixtureKey(t)
	wrong, _ := fixtureKey(t)
	cfg := receiverConfig{Login: "test-user", PublicKey: fixturePublic(client)}
	server, err := cfg.serverConfig(host)
	if err != nil {
		t.Fatal(err)
	}
	r := receiver{config: server}
	receiverClient(t, r.pipes, nil, cfg.Login, host, wrong, false)
	receiverClient(t, r.pipes, nil, "other", host, client, false)
	receiverClient(t, r.pipes, nil, cfg.Login, wrong, client, false)
}

func TestReceiverExecAndPty(t *testing.T) {
	client, _ := fixtureReceiver(t, func(ctx context.Context, ch ssh.Channel, command string,
		term terminalSize, resize <-chan terminalSize) (uint32, error) {
		if command == "test-command" && term == (terminalSize{}) {
			io.Copy(ch, ch)
			io.WriteString(ch.Stderr(), "test-error")
			return 17, nil
		}
		if command == "" && term == (terminalSize{80, 24}) {
			select {
			case size := <-resize:
				if size == (terminalSize{100, 30}) {
					return 0, nil
				}
			case <-ctx.Done():
			}
		}
		return 1, nil
	})
	session, err := client.NewSession()
	if err != nil {
		t.Fatal(err)
	}
	var stderr bytes.Buffer
	session.Stdin = strings.NewReader("test-in")
	session.Stderr = &stderr
	out, err := session.Output("test-command")
	var exit *ssh.ExitError
	if !errors.As(err, &exit) || exit.ExitStatus() != 17 || string(out) != "test-in" || stderr.String() != "test-error" {
		t.Fatalf("unexpected exec result: %v %q %q", err, out, stderr.String())
	}
	shell, err := client.NewSession()
	if err != nil {
		t.Fatal(err)
	}
	if shell.Setenv("PATH", "other") == nil || shell.RequestSubsystem("other") == nil {
		t.Fatal("accepted unsupported request")
	}
	if err := shell.RequestPty("xterm", 24, 80, nil); err != nil {
		t.Fatal(err)
	}
	if shell.RequestPty("xterm", 24, 80, nil) == nil {
		t.Fatal("accepted duplicate PTY")
	}
	if err := shell.Shell(); err != nil {
		t.Fatal(err)
	}
	if err := shell.WindowChange(30, 100); err != nil {
		t.Fatal(err)
	}
	if err := shell.Wait(); err != nil {
		t.Fatal(err)
	}
}

func TestReceiverSftpTemporaryWorkspace(t *testing.T) {
	client, home := fixtureReceiver(t, nil)
	fs, err := sftp.NewClient(client)
	if err != nil {
		t.Fatal(err)
	}
	defer fs.Close()
	f, err := fs.Create("sample.txt")
	if err != nil {
		t.Fatal(err)
	}
	if _, err := f.Write([]byte("only this fixture")); err != nil {
		t.Fatal(err)
	}
	if err := f.Close(); err != nil {
		t.Fatal(err)
	}
	contents, err := os.ReadFile(filepath.Join(home, "sample.txt"))
	if err != nil || string(contents) != "only this fixture" {
		t.Fatalf("SFTP temporary file: %v", err)
	}
}

func TestReceiverLocalForwardAndPipeCancellation(t *testing.T) {
	stopped := make(chan struct{})
	client, _ := fixtureReceiver(t, func(ctx context.Context, ch ssh.Channel, command string,
		term terminalSize, resize <-chan terminalSize) (uint32, error) {
		defer close(stopped)
		<-ctx.Done()
		return 0, ctx.Err()
	})
	for _, address := range []string{"192.0.2.8:1234", "external.invalid:5432", "127.0.0.1:0"} {
		if _, err := client.Dial("tcp", address); err == nil {
			t.Fatal("accepted prohibited forward")
		}
	}
	if ok, _, err := client.SendRequest("tcpip-forward", true, nil); err != nil || ok {
		t.Fatal("reverse forward not rejected")
	}
	listener, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer listener.Close()
	forward, err := client.Dial("tcp", listener.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	defer forward.Close()
	conn, err := listener.Accept()
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close()
	conn.SetDeadline(time.Now().Add(5 * time.Second))
	if _, err := forward.Write([]byte("A")); err != nil {
		t.Fatal(err)
	}
	var b [1]byte
	if _, err := io.ReadFull(conn, b[:]); err != nil || b[0] != 'A' {
		t.Fatal("local forwarding failed")
	}
	session, err := client.NewSession()
	if err != nil {
		t.Fatal(err)
	}
	if err := session.Start("temporary"); err != nil {
		t.Fatal(err)
	}
	client.Close()
	select {
	case <-stopped:
	case <-time.After(3 * time.Second):
		t.Fatal("active session did not stop")
	}
	if n, err := conn.Read(b[:]); n != 0 || err != io.EOF {
		t.Fatal("active forward did not close")
	}
}
