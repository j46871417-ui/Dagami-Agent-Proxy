package portable

import (
	"context"
	"errors"
	"os"
	"os/exec"
	"runtime"
	"time"
)

func terminalCommand(runner, dir, id, home string) string {
	return "cd " + shellQuote(home) + " && " + shellQuote(runner) + " --state-dir " + shellQuote(dir) + " run " + shellQuote(id)
}

// Terminal owns the TTY; the attached runner owns its bridge until CLI exit.
func (c *Controller) LaunchTerminal(id string) error {
	c.mu.Lock()
	allowed := false
	for _, app := range c.state.Apps {
		allowed = allowed || app.ID == id && app.Console && app.Path != ""
	}
	dir, disabled := c.dir, c.preview || c.recovering
	c.mu.Unlock()
	if runtime.GOOS != "darwin" || disabled || !allowed {
		return errors.New("выберите установленный CLI на macOS")
	}
	runner, err := os.Executable()
	if err != nil {
		return err
	}
	home, err := os.UserHomeDir()
	if err != nil {
		return err
	}
	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
	defer cancel()
	// Pass shell text as argv, never interpolate it into AppleScript source.
	if err := exec.CommandContext(ctx, "/usr/bin/osascript", "-e", "on run argv\ntell application \"Terminal\"\nactivate\ndo script (item 1 of argv)\nend tell\nend run", terminalCommand(runner, dir, id, home)).Run(); err != nil {
		return errors.New("не удалось открыть Terminal; разрешите Dagami управление Terminal в настройках macOS → Конфиденциальность и безопасность → Автоматизация, либо выполните команду run вручную")
	}
	return nil
}
