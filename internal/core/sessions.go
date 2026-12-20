package core

import (
	"context"
	"sync"
	"time"
)

// SessionSnapshot is an immutable view of a tracked active session.
type SessionSnapshot struct {
	ID            string    `json:"id"`
	AppID         string    `json:"app_id"`
	RouteKind     RouteKind `json:"route_kind"`
	StartedAt     time.Time `json:"started_at"`
	BytesSent     int64     `json:"bytes_sent"`
	BytesReceived int64     `json:"bytes_received"`
}

type trackedSession struct {
	snap   SessionSnapshot
	cancel context.CancelFunc
}

// SessionRegistry tracks bounded active sessions with explicit cancellation.
type SessionRegistry struct {
	mu       sync.Mutex
	maxCount int
	items    map[string]*trackedSession
}

// NewSessionRegistry allocates a registry capped at maxCount concurrent sessions.
func NewSessionRegistry(maxCount int) *SessionRegistry {
	if maxCount <= 0 {
		maxCount = 128
	}
	return &SessionRegistry{
		maxCount: maxCount,
		items:    make(map[string]*trackedSession),
	}
}

// Start registers a session and returns a cancellable context scoped to it.
func (r *SessionRegistry) Start(parent context.Context, id, appID string, kind RouteKind) (context.Context, error) {
	if id == "" {
		return nil, NewError(ErrValidation, "session id is required", nil)
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	if _, exists := r.items[id]; exists {
		return nil, NewError(ErrValidation, "session id already active", nil)
	}
	if len(r.items) >= r.maxCount {
		return nil, NewError(ErrCancelled, "session registry capacity reached", nil)
	}
	ctx, cancel := context.WithCancel(parent)
	r.items[id] = &trackedSession{
		snap: SessionSnapshot{
			ID:        id,
			AppID:     appID,
			RouteKind: kind,
			StartedAt: time.Now().UTC(),
		},
		cancel: cancel,
	}
	return ctx, nil
}

// AddTraffic updates byte counters safely for an active session.
func (r *SessionRegistry) AddTraffic(id string, sent, recv int64) {
	r.mu.Lock()
	if s, ok := r.items[id]; ok {
		if sent > 0 {
			s.snap.BytesSent += sent
		}
		if recv > 0 {
			s.snap.BytesReceived += recv
		}
	}
	r.mu.Unlock()
}

// End cancels and removes a single session if present.
func (r *SessionRegistry) End(id string) {
	r.mu.Lock()
	s, ok := r.items[id]
	if ok {
		delete(r.items, id)
	}
	r.mu.Unlock()
	if ok && s.cancel != nil {
		s.cancel()
	}
}

// CancelAll cancels and clears all active sessions (used on shutdown).
func (r *SessionRegistry) CancelAll() int {
	r.mu.Lock()
	list := make([]context.CancelFunc, 0, len(r.items))
	for id, s := range r.items {
		list = append(list, s.cancel)
		delete(r.items, id)
	}
	r.mu.Unlock()
	for _, cancel := range list {
		if cancel != nil {
			cancel()
		}
	}
	return len(list)
}

// List returns independent snapshots of all currently active sessions.
func (r *SessionRegistry) List() []SessionSnapshot {
	r.mu.Lock()
	defer r.mu.Unlock()
	out := make([]SessionSnapshot, 0, len(r.items))
	for _, s := range r.items {
		out = append(out, s.snap)
	}
	return out
}
