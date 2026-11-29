//go:build !windows

package main

import (
	"errors"
	"os"
	"syscall"
)

func lockPortFile(path string, create bool) (*os.File, error) {
	flags, lock := os.O_RDONLY, syscall.LOCK_SH
	if create {
		flags, lock = os.O_RDWR|os.O_CREATE, syscall.LOCK_EX
	}
	f, err := os.OpenFile(path, flags, 0600)
	if err != nil {
		return nil, err
	}
	if err = syscall.Flock(int(f.Fd()), lock|syscall.LOCK_NB); err != nil {
		f.Close()
		return nil, err
	}
	return f, nil
}
func portFileBusy(err error) bool { return errors.Is(err, syscall.EWOULDBLOCK) }
