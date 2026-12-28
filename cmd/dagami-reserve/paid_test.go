package main

import (
	"context"
	"dagami.local/agentproxy/internal/managed"
	"net/http"
	"testing"
	"time"
)

func TestPaidSelectionNeverFallsBackToOwnOrFree(t *testing.T) {
	up := map[string]routeHealth{"openai": {Up: true, Checked: time.Now()}}
	pool := &routePool{routes: []*exitRoute{
		{spec: routeSpec{Name: "own-us"}, health: up},
		{spec: routeSpec{Name: "paid_accidental_direct", RequireForeign: true}, health: up, foreign: true},
		{spec: routeSpec{Name: "paid_free", Proxy: "http://1.1.1.1:80", RequireForeign: true, Public: true}, health: up, foreign: true},
	}}
	conn, status := pool.Dial(managed.WithPaidPool(context.Background()), "fixture", "api.openai.com:443")
	if conn != nil || status != http.StatusServiceUnavailable {
		t.Fatal("paid mode used an unowned, direct or public route", status)
	}
}

func TestOrdinaryRouteCannotUsePrivateInventory(t *testing.T) {
	pool := &routePool{routes: []*exitRoute{{spec: routeSpec{Name: "paid_owner", Proxy: "socks5://1.1.1.1:1080", RequireForeign: true}, foreign: true, health: map[string]routeHealth{"openai": {Up: true, Checked: time.Now()}}}}}
	conn, status := pool.Dial(context.Background(), "fixture", "api.openai.com:443")
	if conn != nil || status != http.StatusServiceUnavailable {
		t.Fatal("ordinary mode entered private inventory", status)
	}
}

func TestPaidSubscribersGetStickyDedicatedRouteOrdering(t *testing.T) {
	up := map[string]routeHealth{"openai": {Up: true, Checked: time.Now()}}
	r1 := &exitRoute{spec: routeSpec{Name: "paid_a", Proxy: "socks5://1.1.1.1:1080", RequireForeign: true}, foreign: true, health: up}
	r2 := &exitRoute{spec: routeSpec{Name: "paid_b", Proxy: "socks5://2.2.2.2:1080", RequireForeign: true}, foreign: true, health: up}
	r3 := &exitRoute{spec: routeSpec{Name: "paid_c", Proxy: "socks5://3.3.3.3:1080", RequireForeign: true}, foreign: true, health: up}
	pool := &routePool{routes: []*exitRoute{r1, r2, r3}}

	seenFirst := map[string]bool{}
	for i := 1; i <= 20; i++ {
		sub := "sub_" + string(rune('a'+i))
		order1 := pool.orderedForSubscriber([]*exitRoute{r1, r2, r3}, true, sub)
		order2 := pool.orderedForSubscriber([]*exitRoute{r1, r2, r3}, true, sub)
		if len(order1) != 3 || order1[0] != order2[0] {
			t.Fatalf("unstable subscriber route order for %s", sub)
		}
		seenFirst[order1[0].spec.Name] = true
	}
	if len(seenFirst) < 2 {
		t.Fatalf("expected subscribers to spread across paid exits, got %v", seenFirst)
	}
}
