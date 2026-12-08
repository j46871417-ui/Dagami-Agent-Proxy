package portable

import (
	"context"
	"errors"
	"net"
	"reflect"
	"strings"
	"testing"
	"time"
)

func TestComparisonUsesOnlyRequestedProfiles(t *testing.T) {
	controller := &Controller{state: State{Active: "first", Profiles: []Profile{
		{ID: "first", Proxy: "http://127.0.0.1:1"},
		{ID: "paid", Managed: true, Paid: true},
	}}}
	check := func(ids, want []string) {
		t.Helper()
		profiles, err := controller.comparisonProfiles(ids)
		if err != nil {
			t.Fatal(err)
		}
		var got []string
		for _, profile := range profiles {
			got = append(got, profile.ID)
		}
		if !reflect.DeepEqual(got, want) {
			t.Fatalf("selected %v, want %v", got, want)
		}
	}
	check(nil, []string{"direct", "first"})
	check([]string{"paid", "direct", "paid"}, []string{"direct", "paid"})
	if _, err := controller.comparisonProfiles([]string{"missing"}); err == nil {
		t.Fatal("unknown profile was accepted")
	}
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	if _, err := controller.CompareRoutes(ctx, "codex", nil); !errors.Is(err, context.Canceled) {
		t.Fatalf("got %v after cancellation", err)
	}
}

func TestComparisonSeparatesHTTPSFromServiceRejection(t *testing.T) {
	route := RouteComparison{Results: []ProbeResult{
		{Status: 403}, {Status: 204}, {Error: "сбой TLS"},
	}}
	if summary := route.Summary(); !strings.Contains(summary, "HTTPS: 2/3") || !strings.HasSuffix(summary, "1/3") {
		t.Fatalf("unexpected summary: %s", summary)
	}
}

func TestSelectingProfileKeepsExistingBridge(t *testing.T) {
	controller, err := NewController(t.TempDir(), false)
	if err != nil {
		t.Fatal(err)
	}
	if err := controller.SaveProfile("Другой", "http://127.0.0.1:1"); err != nil {
		t.Fatal(err)
	}
	otherID := controller.Snapshot().State.Active
	if err := controller.SelectProfile("direct"); err != nil {
		t.Fatal(err)
	}
	bridge, err := controller.OpenBridge()
	if err != nil {
		t.Fatal(err)
	}
	defer bridge.Close()
	controller.sessions["fixture"] = &session{SessionInfo: SessionInfo{Profile: "direct"}, bridge: bridge}
	if err := controller.SelectProfile(otherID); err != nil {
		t.Fatal(err)
	}

	snapshot := controller.Snapshot()
	if snapshot.State.Active != otherID || snapshot.Sessions[0].Profile != "direct" {
		t.Fatalf("active profile or existing session changed incorrectly")
	}
	conn, err := net.DialTimeout("tcp", strings.TrimPrefix(bridge.URL(), "http://"), time.Second)
	if err != nil {
		t.Fatalf("existing bridge was closed: %v", err)
	}
	conn.Close()
}
