//go:build !routing_only

package portable

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net/netip"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"time"
)

type dnsInterfaceState struct {
	Interface     string   `json:"interface"`
	Before        []string `json:"before"`
	Applied       []string `json:"applied"`
	SearchDomains []string `json:"search_domains,omitempty"`
}

type dnsBackup struct {
	Version        int                 `json:"version"`
	OS             string              `json:"os"`
	Interface      string              `json:"interface"`
	Before         []string            `json:"before"`
	Applied        string              `json:"applied"`
	AppliedServers []string            `json:"applied_servers,omitempty"`
	SearchDomains  []string            `json:"search_domains,omitempty"`
	Interfaces     []dnsInterfaceState `json:"interfaces,omitempty"`
	ResetMode      bool                `json:"reset_mode,omitempty"`
}

type RecoveryPreviewItem struct {
	Item           string `json:"item"`
	Original       string `json:"original"`
	Applied        string `json:"applied"`
	Current        string `json:"current"`
	ProposedAction string `json:"proposedAction"`
	SkipReason     string `json:"skipReason,omitempty"`
}

func (b dnsBackup) appliedList() ([]string, error) {
	if len(b.AppliedServers) > 0 {
		return normalizeDNS(b.AppliedServers)
	}
	if strings.TrimSpace(b.Applied) == "" {
		return nil, errors.New("в журнале DNS не указаны применённые серверы")
	}
	return normalizeDNS([]string{b.Applied})
}

func validDNSInterface(iface string) bool {
	return iface != "" && len(iface) <= 128 && !strings.HasPrefix(iface, "-") && !strings.ContainsAny(iface, "\x00\r\n")
}

func parseDNSAddr(value string) (string, error) {
	addr, err := netip.ParseAddr(strings.TrimSpace(value))
	if err != nil {
		return "", errors.New("некорректный адрес в журнале DNS")
	}
	return addr.String(), nil
}

func normalizeDNS(values []string) ([]string, error) {
	normalized := make([]string, 0, len(values))
	for _, v := range values {
		addr, err := parseDNSAddr(v)
		if err != nil {
			return nil, err
		}
		normalized = append(normalized, addr)
	}
	return normalized, nil
}

func parseResolvectlDNS(text string) ([]string, error) {
	_, tail, ok := strings.Cut(text, ":")
	if !ok {
		return nil, errors.New("неизвестный ответ resolvectl")
	}
	result := []string{}
	for _, v := range strings.Fields(tail) {
		addr, err := netip.ParseAddr(v)
		if err != nil {
			return nil, errors.New("не удалось однозначно прочитать прежний DNS; запись отменена")
		}
		result = append(result, addr.String())
	}
	return result, nil
}

type dnsRead func(context.Context, string) ([]string, error)
type dnsWrite func(context.Context, string, []string) error

func readDNSBackupFile(path, platform string) (dnsBackup, error) {
	stat, statErr := os.Lstat(path)
	if statErr != nil {
		if os.IsNotExist(statErr) {
			return dnsBackup{}, statErr
		}
		return dnsBackup{}, fmt.Errorf("не удалось проверить журнал DNS: %w", statErr)
	}
	if !stat.Mode().IsRegular() || stat.Size() > 32768 {
		return dnsBackup{}, errors.New("нет доступного журнала DNS")
	}
	raw, err := os.ReadFile(path)
	if err != nil {
		return dnsBackup{}, err
	}
	var backup dnsBackup
	if err = json.Unmarshal(raw, &backup); err != nil || backup.Version != 1 || backup.OS != platform || !validDNSInterface(backup.Interface) {
		return dnsBackup{}, errors.New("журнал DNS повреждён или относится к другой системе")
	}
	if _, err = backup.appliedList(); err != nil {
		return dnsBackup{}, errors.New("журнал DNS повреждён или относится к другой системе")
	}
	return backup, nil
}

func previewUnixDNS(ctx context.Context, dir, platform string, read dnsRead) ([]RecoveryPreviewItem, error) {
	path := filepath.Join(dir, "dns-backup.json")
	backup, err := readDNSBackupFile(path, platform)
	if err != nil {
		if os.IsNotExist(err) {
			return []RecoveryPreviewItem{}, nil
		}
		return []RecoveryPreviewItem{{
			Item:           "dns-backup.json",
			ProposedAction: "skip",
			SkipReason:     err.Error(),
		}}, err
	}
	entries := backup.Interfaces
	if len(entries) == 0 {
		applied, appErr := backup.appliedList()
		if appErr != nil {
			return nil, appErr
		}
		entries = []dnsInterfaceState{{
			Interface:     backup.Interface,
			Before:        backup.Before,
			Applied:       applied,
			SearchDomains: backup.SearchDomains,
		}}
	}
	items := make([]RecoveryPreviewItem, 0, len(entries))
	for _, entry := range entries {
		before, err := normalizeDNS(entry.Before)
		if err != nil {
			items = append(items, RecoveryPreviewItem{
				Item:           "DNS: " + entry.Interface,
				ProposedAction: "skip",
				SkipReason:     err.Error(),
			})
			continue
		}
		applied, err := normalizeDNS(entry.Applied)
		if err != nil {
			items = append(items, RecoveryPreviewItem{
				Item:           "DNS: " + entry.Interface,
				Original:       strings.Join(before, ", "),
				ProposedAction: "skip",
				SkipReason:     err.Error(),
			})
			continue
		}
		item := RecoveryPreviewItem{
			Item:     "DNS: " + entry.Interface,
			Original: strings.Join(before, ", "),
			Applied:  strings.Join(applied, ", "),
		}
		now, err := read(ctx, entry.Interface)
		if err != nil {
			item.ProposedAction = "skip"
			item.SkipReason = err.Error()
			items = append(items, item)
			continue
		}
		item.Current = strings.Join(now, ", ")
		switch {
		case slices.Equal(now, before):
			item.ProposedAction = "noop"
			item.SkipReason = "already matches original"
		case slices.Equal(now, applied):
			item.ProposedAction = "restore"
		default:
			item.ProposedAction = "skip"
			item.SkipReason = "DNS changed outside Dagami"
		}
		items = append(items, item)
	}
	return items, nil
}

func changeUnixDNS(ctx context.Context, dir, platform, operation, server, iface string, read dnsRead, write dnsWrite) (string, error) {
	path := filepath.Join(dir, "dns-backup.json")
	archive := func() error { return os.Rename(path, path+".restored-"+ID()) }
	stat, statErr := os.Lstat(path)
	if operation == "restore" {
		if statErr != nil {
			if os.IsNotExist(statErr) {
				return "", errors.New("нет доступного журнала DNS")
			}
			return "", fmt.Errorf("не удалось проверить журнал DNS: %w", statErr)
		}
		if !stat.Mode().IsRegular() || stat.Size() > 32768 {
			return "", errors.New("нет доступного журнала DNS")
		}
		backup, err := readDNSBackupFile(path, platform)
		if err != nil {
			return "", err
		}
		before, err := normalizeDNS(backup.Before)
		if err != nil {
			return "", err
		}
		applied, err := backup.appliedList()
		if err != nil {
			return "", err
		}
		now, err := read(ctx, backup.Interface)
		if err != nil {
			return "", err
		}
		if !slices.Equal(now, before) {
			if !slices.Equal(now, applied) {
				return "", errors.New("DNS изменён вне Dagami; журнал сохранён")
			}
			if err = write(ctx, backup.Interface, before); err != nil {
				return "", err
			}
			now, err = read(ctx, backup.Interface)
			if err != nil || !slices.Equal(now, before) {
				return "", errors.New("откат не подтверждён; журнал сохранён")
			}
		}
		if err = archive(); err != nil {
			return "", err
		}
		return "Прежний DNS восстановлен", nil
	}
	if operation != "apply" {
		return "", errors.New("используйте восстановление DNS выбранной службы")
	}
	if !validDNSInterface(iface) {
		return "", errors.New("укажите точное имя сетевой службы или интерфейса")
	}
	server, err := parseDNSAddr(server)
	if err != nil {
		return "", errors.New("укажите IP DNS-сервера")
	}
	if statErr == nil {
		return "", errors.New("сначала восстановите DNS из существующего журнала")
	}
	if !os.IsNotExist(statErr) {
		return "", fmt.Errorf("не удалось проверить существующий журнал DNS: %w", statErr)
	}
	before, err := read(ctx, iface)
	if err != nil {
		return "", err
	}
	before, err = normalizeDNS(before)
	if err != nil {
		return "", err
	}
	target := []string{server}
	if slices.Equal(before, target) {
		return "DNS уже соответствует выбранному адресу", nil
	}
	backup := dnsBackup{
		Version:        1,
		OS:             platform,
		Interface:      iface,
		Before:         before,
		Applied:        server,
		AppliedServers: target,
	}
	data, err := json.MarshalIndent(backup, "", "  ")
	if err != nil {
		return "", err
	}
	if len(data) > 32768 {
		return "", errors.New("список прежних DNS слишком велик для журнала; запись отменена")
	}
	if err = atomicWrite(path, data, 0600); err != nil {
		return "", err
	}
	writeErr := write(ctx, iface, target)
	// Verify a cancelled/failed external command before deciding whether its
	// journal can be retired. A caller may have lost the window after the write.
	verifyCtx, cancel := context.WithTimeout(context.WithoutCancel(ctx), 10*time.Second)
	defer cancel()
	after, err := read(verifyCtx, iface)
	if err != nil {
		if writeErr != nil {
			return "", fmt.Errorf("не удалось проверить применение DNS (%v); ошибка записи: %w; журнал сохранён", err, writeErr)
		}
		return "", fmt.Errorf("не удалось проверить применение DNS: %w; журнал сохранён", err)
	}
	if slices.Equal(after, target) && writeErr == nil {
		return "DNS записан и подтверждён; прежние значения сохранены", nil
	}
	if slices.Equal(after, before) {
		if archErr := archive(); archErr != nil {
			if writeErr != nil {
				return "", fmt.Errorf("DNS остался прежним (%v); не удалось архивировать журнал: %w", writeErr, archErr)
			}
			return "", fmt.Errorf("DNS остался прежним; не удалось архивировать журнал: %w", archErr)
		}
		if writeErr != nil {
			return "", fmt.Errorf("DNS остался прежним: %w", writeErr)
		}
		return "", errors.New("DNS остался прежним")
	}
	if writeErr != nil {
		return "", fmt.Errorf("изменение DNS не подтверждено (%w); доступен откат из сохранённого журнала", writeErr)
	}
	return "", errors.New("изменение DNS не подтверждено; доступен откат из сохранённого журнала")
}
