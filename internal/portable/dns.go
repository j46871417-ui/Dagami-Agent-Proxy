//go:build !routing_only

package portable

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net"
	"os"
	"strings"
)

const RoutingOnly = false

func (c *Controller) DNSStatus(ctx context.Context) (any, error) { return dnsStatus(ctx) }
func (c *Controller) DNSChange(ctx context.Context, operation, server, iface string) (any, error) {
	if c.preview {
		return nil, errors.New("DNS отключён в превью")
	}
	if !c.dnsMu.TryLock() {
		return nil, errors.New("дождитесь завершения текущей DNS-операции")
	}
	defer c.dnsMu.Unlock()
	if operation != "apply" && operation != "restore" && operation != "reset" {
		return nil, errors.New("неизвестная операция")
	}
	if operation == "apply" && net.ParseIP(strings.TrimSpace(server)) == nil {
		return nil, errors.New("для ручной записи укажите IP DNS-сервера")
	}
	value, e := dnsChange(ctx, c.dir, operation, strings.TrimSpace(server), iface)
	c.mu.Lock()
	if e != nil {
		c.eventLocked("DNS: операция не подтверждена — " + e.Error())
	} else {
		c.eventLocked("DNS: " + operation + " выполнена; итог: " + value)
	}
	c.mu.Unlock()
	return value, e
}

func hasActiveWindowsDNSState(path string) (bool, error) {
	stat, err := os.Lstat(path)
	if err != nil {
		if os.IsNotExist(err) {
			return false, nil
		}
		return false, fmt.Errorf("не удалось проверить журнал DNS Windows: %w", err)
	}
	if !stat.Mode().IsRegular() || stat.Size() > 4*1024*1024 {
		return false, errors.New("некорректный файл журнала DNS Windows; он сохранён для восстановления")
	}
	raw, err := os.ReadFile(path)
	if err != nil {
		return false, fmt.Errorf("не удалось прочитать журнал DNS Windows: %w", err)
	}
	var state struct {
		Status string `json:"Status"`
	}
	if err = json.Unmarshal(raw, &state); err != nil || strings.TrimSpace(state.Status) == "" {
		return false, errors.New("журнал DNS Windows повреждён; он сохранён для восстановления")
	}
	return state.Status != "Restored" && state.Status != "Released", nil
}

func PreviewRecovery(ctx context.Context, dir string) ([]RecoveryPreviewItem, error) {
	return previewDNSRecovery(ctx, dir)
}

func restoreRecordedDNS(ctx context.Context, dir string) (bool, error) {
	recorded, err := hasRecordedDNS(dir)
	if err != nil {
		return false, err
	}
	if !recorded {
		return false, nil
	}
	_, err = dnsChange(ctx, dir, "restore", "", "")
	return err == nil, err
}

func (c *Controller) restoreDNS(ctx context.Context) (bool, error) {
	if !c.dnsMu.TryLock() {
		return false, errors.New("дождитесь завершения текущей DNS-операции")
	}
	defer c.dnsMu.Unlock()
	return restoreRecordedDNS(ctx, c.dir)
}
