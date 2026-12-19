//go:build windows

package portable

import "testing"

func TestProtectSecretEmptyString(t *testing.T) {
	if _, err := protectSecret("test-id", ""); err == nil {
		t.Fatal("expected error for empty secret, got nil")
	}
}
