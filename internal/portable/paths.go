package portable

import (
	"errors"
	"net/url"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
)

// Finder does not inherit the interactive shell's PATH. Do not execute shell
// startup files merely to discover an application.
func executableDirs(home, inherited string) []string {
	dirs := filepath.SplitList(inherited)
	for _, dir := range []string{".local/bin", ".npm-global/bin", ".volta/bin", ".asdf/shims", ".local/share/mise/shims", ".bun/bin", "Library/pnpm"} {
		dirs = append(dirs, filepath.Join(home, filepath.FromSlash(dir)))
	}
	for _, pattern := range []string{".nvm/versions/node/*/bin", ".local/share/fnm/node-versions/*/installation/bin", "Library/Application Support/fnm/node-versions/*/installation/bin"} {
		matches, _ := filepath.Glob(filepath.Join(home, filepath.FromSlash(pattern)))
		for i := len(matches) - 1; i >= 0; i-- {
			dirs = append(dirs, matches[i])
		}
	}
	dirs = append(dirs, "/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/bin", "/usr/sbin", "/sbin")
	seen := map[string]bool{}
	var result []string
	for _, dir := range dirs {
		if filepath.IsAbs(dir) && !seen[dir] {
			result = append(result, dir)
			seen[dir] = true
		}
	}
	return result
}

func commandPath(command string) (string, error) {
	if path, err := exec.LookPath(command); err == nil && filepath.IsAbs(path) {
		return path, nil
	}
	if runtime.GOOS != "windows" {
		home, _ := os.UserHomeDir()
		for _, dir := range executableDirs(home, os.Getenv("PATH")) {
			if path, err := resolveExecutable(filepath.Join(dir, command)); err == nil {
				return path, nil
			}
		}
	}
	return "", errors.New("команда не найдена; укажите полный путь")
}

func applicationPath(value string) (string, error) {
	value = strings.TrimSpace(value)
	if len(value) >= 2 && ((value[0] == '"' && value[len(value)-1] == '"') || (value[0] == '\'' && value[len(value)-1] == '\'')) {
		value = value[1 : len(value)-1]
	}
	if value == "" {
		return "", errors.New("укажите путь или имя команды")
	}
	if runtime.GOOS == "darwin" {
		if strings.HasPrefix(value, "file://") {
			u, err := url.Parse(value)
			if err != nil || (u.Host != "" && u.Host != "localhost") || u.RawQuery != "" || u.Fragment != "" {
				return "", errors.New("укажите локальный путь к приложению")
			}
			value = u.Path
		} else if _, err := os.Stat(value); err != nil {
			// Accept Terminal-style escaped spaces without evaluating shell input.
			value = strings.ReplaceAll(value, `\ `, " ")
		}
	}
	if value == "~" || strings.HasPrefix(value, "~/") {
		home, err := os.UserHomeDir()
		if err != nil {
			return "", err
		}
		if value == "~" {
			value = home
		} else {
			value = filepath.Join(home, strings.TrimPrefix(value, "~/"))
		}
	}
	if !strings.ContainsAny(value, `/\`) {
		if path, err := commandPath(value); err == nil {
			return resolveExecutable(path)
		}
	}
	path, err := filepath.Abs(value)
	if err != nil {
		return "", err
	}
	return resolveExecutable(path)
}
