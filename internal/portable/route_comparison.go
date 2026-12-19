package portable

import (
	"context"
	"errors"
	"fmt"
	"strings"
	"sync"
)

const MaxComparisonProfiles = 3

type RouteComparison struct {
	ID      string
	Name    string
	Paid    bool
	Results []ProbeResult
	Error   string
}

func serviceRejected(status int) bool {
	return status == 403 || status == 451 || status >= 500
}

func (r RouteComparison) Summary() string {
	if r.Error != "" {
		return r.Error
	}
	answered, accepted := 0, 0
	for _, result := range r.Results {
		if result.Status != 0 {
			answered++
			if !serviceRejected(result.Status) {
				accepted++
			}
		}
	}
	return fmt.Sprintf("HTTPS: %d/%d · без HTTP 403, 451, 5xx: %d/%d", answered, len(r.Results), accepted, len(r.Results))
}

func (r RouteComparison) Report() string {
	var report strings.Builder
	fmt.Fprintf(&report, "%s [%s]", Redact(r.Name), r.ID)
	if r.Paid {
		report.WriteString(" · платный профиль")
	}
	fmt.Fprintf(&report, "\n%s\n", r.Summary())
	for _, result := range r.Results {
		detail := result.Error
		if detail == "" {
			detail = fmt.Sprintf("HTTP %d", result.Status)
		}
		fmt.Fprintf(&report, "  %s · %s · %d мс\n", result.Host, detail, result.MS)
	}
	return report.String()
}

// CompareRoutes uses the system route and explicitly selected profiles. With
// no IDs, it compares the system route with the controller's active profile.
func (c *Controller) CompareRoutes(ctx context.Context, service string, ids []string) ([]RouteComparison, error) {
	if c.preview {
		return nil, errors.New("сравнение маршрутов отключено в превью")
	}
	hosts := probeHosts(service)
	if len(hosts) == 0 {
		return nil, errors.New("выберите сервис для сравнения")
	}
	profiles, err := c.comparisonProfiles(ids)
	if err != nil {
		return nil, err
	}
	if err := ctx.Err(); err != nil {
		return nil, err
	}
	type resolvedRoute struct {
		profile Profile
		bridge  *Bridge
		err     error
	}
	resolved := make([]resolvedRoute, len(profiles))
	for i, profile := range profiles {
		if err := ctx.Err(); err != nil {
			return nil, err
		}
		bridge, err := routeForProfile(profile)
		resolved[i] = resolvedRoute{profile: profile, bridge: bridge, err: err}
	}
	results := make([]RouteComparison, len(resolved))
	var workers sync.WaitGroup
	for i, item := range resolved {
		workers.Add(1)
		go func(i int, item resolvedRoute) {
			defer workers.Done()
			result := RouteComparison{ID: item.profile.ID, Name: item.profile.Name, Paid: item.profile.Paid}
			if item.err == nil {
				result.Results = probeRoute(ctx, item.bridge, hosts)
			} else {
				result.Error = "профиль недоступен. Проверьте настройки подключения"
			}
			results[i] = result
		}(i, item)
	}
	workers.Wait()
	return results, ctx.Err()
}

func (c *Controller) comparisonProfiles(ids []string) ([]Profile, error) {
	if len(ids) > MaxComparisonProfiles {
		return nil, fmt.Errorf("за один раз можно указать до %d профилей", MaxComparisonProfiles)
	}
	c.mu.Lock()
	defer c.mu.Unlock()
	if len(ids) == 0 && c.state.Active != "" {
		ids = []string{c.state.Active}
	}
	direct := Profile{ID: "direct", Name: "Системный маршрут / VPN", Proxy: "direct"}
	profiles := []Profile{direct}
	seen := map[string]bool{direct.ID: true}
	for _, id := range ids {
		if seen[id] {
			continue
		}
		found := false
		for _, profile := range c.state.Profiles {
			if profile.ID == id {
				profiles = append(profiles, profile)
				found = true
				break
			}
		}
		if !found {
			return nil, errors.New("профиль для сравнения не найден. Список: profiles")
		}
		seen[id] = true
	}
	return profiles, nil
}
