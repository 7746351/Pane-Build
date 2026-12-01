// 通过 go test -overlay 只读地加入本机联调。该测试仅提供网页登录，
// 使用正常的认证、会话和设备逻辑，将第三方测试令牌的出站验证留在内存。
package main

import (
	"errors"
	"io"
	"log/slog"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

type localTestSiteverify struct{}

func (localTestSiteverify) RoundTrip(r *http.Request) (*http.Response, error) {
	if r.Method != http.MethodPost || r.URL.String() != "https://challenges.cloudflare.com/turnstile/v0/siteverify" {
		return nil, errors.New("夹具禁止出站请求")
	}
	if err := r.ParseForm(); err != nil {
		return nil, err
	}
	body := `{"success":false}`
	if r.PostForm.Get("secret") == "1x0000000000000000000000000000000AA" && r.PostForm.Get("response") == "XXXX.DUMMY.TOKEN.XXXX" {
		body = `{"success":true}`
	}
	return &http.Response{StatusCode: 200, Header: http.Header{}, Body: io.NopCloser(strings.NewReader(body))}, nil
}

func TestLocalBrowserLogin(t *testing.T) {
	cfg, err := LoadConfig()
	if err != nil {
		t.Fatal(err)
	}
	dir, err := os.Getwd()
	if err != nil {
		t.Fatal(err)
	}
	host, _, err := net.SplitHostPort(cfg.Listen)
	if err != nil || host != "127.0.0.1" || !cfg.Dev || filepath.Clean(cfg.DBPath) != filepath.Join(dir, "test.db") {
		t.Fatal("需要隔离的本机开发库和回环监听地址")
	}
	plans, err := LoadPlans(cfg.PlansFile)
	if err != nil {
		t.Fatal(err)
	}
	priv, err := cfg.signingKey()
	if err != nil {
		t.Fatal(err)
	}
	db, err := OpenDB(cfg.DBPath)
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	http.DefaultTransport = localTestSiteverify{}
	log := slog.New(slog.NewTextHandler(io.Discard, nil))
	service := NewService(cfg, db, plans, newAfdian(cfg), priv, log)
	router := NewAPI(service, log).Routes()
	handler := http.NewServeMux()
	handler.Handle("POST /api/v1/auth/login", router)
	t.Fatal(http.ListenAndServe(cfg.Listen, handler))
}
