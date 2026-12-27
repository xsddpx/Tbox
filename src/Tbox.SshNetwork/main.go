// Tbox.SshNetwork is a child of the desktop app. Control messages only travel
// over inherited pipes. SSH stays end-to-end encrypted between the two peers.
package main

import (
	"bufio"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"log"
	"net"
	"net/netip"
	"net/url"
	"os"
	"path/filepath"
	"regexp"
	"strconv"
	"sync"
	"sync/atomic"
	"time"

	"tailscale.com/envknob"
	"tailscale.com/tailcfg"
	"tailscale.com/tsnet"
)

const port = "2222"

type config struct {
	Dir, Hostname, Control, AuthKey, Proof string
	Port                                   int
}
type request struct {
	Command, ID, Node, Address string
	Enabled                    bool
}
type event struct {
	Route   string `json:"route,omitempty"`
	Latency int    `json:"latency"`
	Event   string `json:"event"`
	Node    string `json:"node,omitempty"`
	ID      string `json:"id,omitempty"`
}
type bridge struct {
	cfg     config
	server  *tsnet.Server
	enabled atomic.Bool
	slots   chan struct{}
	mu      sync.Mutex
	out     *json.Encoder
}

var (
	name    = regexp.MustCompile("^[a-z0-9][a-z0-9-]{0,47}$")
	nonce   = regexp.MustCompile("^[a-f0-9]{64}$")
	nodeID  = regexp.MustCompile("^[1-9][0-9]{0,19}$")
	overlay = netip.MustParsePrefix("100.64.0.0/10")
)

func (c config) valid() bool {
	u, err := url.Parse(c.Control)
	return err == nil && u.Scheme == "https" && u.Hostname() != "" && u.User == nil && c.Control == "https://"+u.Host &&
		filepath.IsAbs(c.Dir) && name.MatchString(c.Hostname) && nonce.MatchString(c.Proof) && c.Port >= 1024 && c.Port <= 65535
}
func (r request) validDial() bool {
	ip, err := netip.ParseAddr(r.Address)
	return r.Command == "dial" && nonce.MatchString(r.ID) && nodeID.MatchString(r.Node) && err == nil && overlay.Contains(ip)
}
func (b *bridge) send(e event) {
	b.mu.Lock()
	defer b.mu.Unlock()
	if b.out.Encode(e) != nil {
		os.Exit(1)
	}
}
func (b *bridge) submit(work func()) bool {
	select {
	case b.slots <- struct{}{}:
		go func() { defer func() { <-b.slots }(); work() }()
		return true
	default:
		return false
	}
}
func (b *bridge) forward(conn net.Conn, id, expected string) bool {
	defer conn.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	lc, err := b.server.LocalClient()
	if err != nil {
		return false
	}
	who, err := lc.WhoIs(ctx, conn.RemoteAddr().String())
	if err != nil || who.Node == nil || who.Node.ID <= 0 {
		return false
	}
	node := strconv.FormatInt(int64(who.Node.ID), 10)
	if expected != "" && node != expected || expected == "" && !b.enabled.Load() {
		return false
	}
	dst, err := net.DialTimeout("tcp4", net.JoinHostPort("127.0.0.1", strconv.Itoa(b.cfg.Port)), 3*time.Second)
	if err != nil {
		return false
	}
	defer dst.Close()
	// The destination is fixed for this process. An incoming tag cannot be a
	// pending outbound connection ID. No caller-supplied username is forwarded.
	if _, err = fmt.Fprintf(dst, "%s %s %s\n", b.cfg.Proof, id, node); err != nil {
		return false
	}
	if target, err := netip.ParseAddrPort(conn.RemoteAddr().String()); err == nil {
		probeCtx, stop := context.WithCancel(context.Background())
		defer stop()
		go b.measure(probeCtx, target.Addr(), node)
	}
	done := make(chan struct{})
	go func() {
		_, _ = io.Copy(conn, dst)
		conn.Close()
		close(done)
	}()
	_, _ = io.Copy(dst, conn)
	dst.Close()
	<-done
	return true
}

// Report an observed route. The existence of a home relay in the peer
// status alone does not tell us whether this connection uses it.
func (b *bridge) measure(ctx context.Context, ip netip.Addr, node string) {
	lc, err := b.server.LocalClient()
	if err != nil || !overlay.Contains(ip) {
		return
	}
	for {
		limit, cancel := context.WithTimeout(ctx, 4*time.Second)
		result, err := lc.Ping(limit, ip, tailcfg.PingDisco)
		cancel()
		if err == nil && result != nil && result.Err == "" {
			e := event{Event: "route", Node: node, Latency: int(result.LatencySeconds*1000 + 0.5)}
			if result.Endpoint != "" {
				e.Route = "direct"
			} else if result.DERPRegionID != 0 {
				e.Route = "relay"
			}
			if e.Route != "" {
				b.send(e)
			}
		}
		select {
		case <-ctx.Done():
			return
		case <-time.After(15 * time.Second):
		}
	}
}
func (b *bridge) dial(r request) {
	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
	defer cancel()
	conn, err := b.server.Dial(ctx, "tcp", net.JoinHostPort(r.Address, port))
	if err != nil || !b.forward(conn, r.ID, r.Node) {
		b.send(event{Event: "failed", ID: r.ID})
	}
}
func (b *bridge) accept(ln net.Listener) {
	for {
		conn, err := ln.Accept()
		if err != nil {
			return
		}
		if !b.enabled.Load() || !b.submit(func() { b.forward(conn, "incoming", "") }) {
			conn.Close()
		}
	}
}
func run() bool {
	scanner := bufio.NewScanner(os.Stdin)
	var c config
	if !scanner.Scan() || json.Unmarshal(scanner.Bytes(), &c) != nil || !c.valid() {
		return false
	}
	if c.AuthKey == "" {
		if _, err := os.Stat(filepath.Join(c.Dir, "tailscaled.state")); err != nil {
			return false
		}
	}
	envknob.SetNoLogsNoSupport()
	discard := func(string, ...any) {}
	srv := &tsnet.Server{Dir: c.Dir, Hostname: c.Hostname, ControlURL: c.Control, AuthKey: c.AuthKey, Logf: discard, UserLogf: discard}
	defer srv.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	defer cancel()
	st, err := srv.Up(ctx)
	if err != nil || st.Self == nil || st.Self.NodeID <= 0 {
		return false
	}
	b := &bridge{cfg: c, server: srv, slots: make(chan struct{}, 32), out: json.NewEncoder(os.Stdout)}
	ln, err := srv.Listen("tcp", ":"+port)
	if err != nil {
		return false
	}
	defer ln.Close()
	go b.accept(ln)
	b.send(event{Event: "ready", Node: strconv.FormatInt(int64(st.Self.NodeID), 10)})
	for scanner.Scan() {
		var r request
		if json.Unmarshal(scanner.Bytes(), &r) != nil {
			return false
		}
		switch r.Command {
		case "receive":
			b.enabled.Store(r.Enabled)
		case "dial":
			if !r.validDial() || !b.submit(func() { b.dial(r) }) {
				b.send(event{Event: "failed", ID: r.ID})
			}
		default:
			return false
		}
	}
	return scanner.Err() == nil
}
func main() {
	log.SetOutput(io.Discard)
	if len(os.Args) != 1 {
		child := len(os.Args) == 3 && os.Args[2] == "--limited-child"
		if (len(os.Args) == 2 || child) && runReceiver(os.Args[1], child) {
			return
		}
		os.Exit(1)
	}
	if !run() {
		os.Exit(1)
	}
}
