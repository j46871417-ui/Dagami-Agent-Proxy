// Package core provides an experimental, platform-independent foundation for
// Dagami Agent Proxy models, config validation, typed errors, redacted
// diagnostics, and bounded rolling statistics.
package core

import (
	"errors"
	"fmt"
	"strings"
)

// ErrorKind classifies failures without leaking secrets or OS-specific types.
type ErrorKind string

const (
	ErrValidation ErrorKind = "validation"
	ErrConfig     ErrorKind = "config"
	ErrNetwork    ErrorKind = "network"
	ErrTLS        ErrorKind = "tls"
	ErrProxy      ErrorKind = "proxy"
	ErrDNS        ErrorKind = "dns"
	ErrAuth       ErrorKind = "auth"
	ErrCancelled  ErrorKind = "cancelled"
	ErrTimeout    ErrorKind = "timeout"
	ErrInternal   ErrorKind = "internal"
)

// Error wraps an operational failure with a stable category and safe message.
type Error struct {
	Kind    ErrorKind `json:"kind"`
	Message string    `json:"message"`
	Cause   error     `json:"-"`
}

func (e *Error) Error() string {
	if e == nil {
		return ""
	}
	msg := Redact(strings.TrimSpace(e.Message))
	if msg == "" && e.Cause != nil {
		msg = Redact(e.Cause.Error())
	}
	if e.Kind == "" {
		return msg
	}
	return fmt.Sprintf("[%s] %s", e.Kind, msg)
}

func (e *Error) Unwrap() error {
	if e == nil {
		return nil
	}
	return e.Cause
}

// SafeMessage returns the redacted human-readable message without the kind prefix.
func (e *Error) SafeMessage() string {
	if e == nil {
		return ""
	}
	if msg := strings.TrimSpace(e.Message); msg != "" {
		return Redact(msg)
	}
	if e.Cause != nil {
		return Redact(e.Cause.Error())
	}
	return ""
}

// NewError creates a typed Error with a redacted message.
func NewError(kind ErrorKind, message string, cause error) *Error {
	return &Error{
		Kind:    kind,
		Message: Redact(message),
		Cause:   cause,
	}
}

// IsKind reports whether err or any wrapped error matches the given ErrorKind.
func IsKind(err error, kind ErrorKind) bool {
	var ce *Error
	if errors.As(err, &ce) {
		return ce.Kind == kind
	}
	return false
}
