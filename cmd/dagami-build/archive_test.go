package main

import (
	"archive/zip"
	"errors"
	"os"
	"path/filepath"
	"testing"
)

func TestFailedBuildPreservesPreviousArchive(t *testing.T) {
	path := filepath.Join(t.TempDir(), "package.zip")
	if err := writeZIP(path, func(z *zip.Writer) error { return zipText(z, "version", "original") }); err != nil {
		t.Fatal(err)
	}
	original, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	if err = writeZIP(path, func(z *zip.Writer) error { return errors.New("fixture source missing") }); err == nil {
		t.Fatal("failed build returned success")
	}
	after, err := os.ReadFile(path)
	if err != nil || string(after) != string(original) {
		t.Fatal("previous archive lost")
	}
}
