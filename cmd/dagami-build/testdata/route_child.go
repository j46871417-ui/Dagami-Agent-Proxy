package main

import (
	"bufio"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/url"
	"os"
	"strings"
	"time"
)

func main() {
	if len(os.Args) != 3 {
		os.Exit(90)
	}
	local, err := url.Parse(os.Getenv("HTTPS_PROXY"))
	if err != nil || local.Hostname() != "127.0.0.1" || local.User != nil {
		os.Exit(91)
	}
	conn, err := net.DialTimeout("tcp", local.Host, 4*time.Second)
	if err != nil {
		os.Exit(92)
	}
	defer conn.Close()
	conn.SetDeadline(time.Now().Add(5 * time.Second))
	target := os.Args[1]
	fmt.Fprintf(conn, "CONNECT %s HTTP/1.1\r\nHost: %s\r\n\r\n", target, target)
	reader := bufio.NewReader(conn)
	reply, err := http.ReadResponse(reader, &http.Request{Method: "CONNECT"})
	if err != nil || reply.StatusCode != 200 {
		os.Exit(93)
	}
	fmt.Fprintf(conn, "GET / HTTP/1.1\r\nHost: %s\r\nConnection: close\r\n\r\n", target)
	reply, err = http.ReadResponse(reader, &http.Request{Method: "GET"})
	if err != nil {
		os.Exit(94)
	}
	body, err := io.ReadAll(reply.Body)
	if err != nil || reply.StatusCode != 200 {
		os.Exit(95)
	}
	value, err := bufio.NewReader(os.Stdin).ReadString('\n')
	if err != nil {
		os.Exit(96)
	}
	fmt.Printf("%s|%s|%s\n", body, strings.TrimSpace(value), os.Args[2])
	fmt.Fprintln(os.Stderr, "fixture-stderr")
	os.Exit(37)
}
