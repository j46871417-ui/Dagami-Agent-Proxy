package core

import (
	"math"
	"sort"
	"sync"
	"time"
)

// Sample records one completed route or probe observation.
type Sample struct {
	Timestamp time.Time `json:"timestamp"`
	Service   string    `json:"service"`
	RouteKind RouteKind `json:"route_kind"`
	LatencyMS int64     `json:"latency_ms"`
	OK        bool      `json:"ok"`
	ErrorKind ErrorKind `json:"error_kind,omitempty"`
}

// StatsSummary aggregates a snapshot of buffered samples.
type StatsSummary struct {
	Count       int     `json:"count"`
	Successes   int     `json:"successes"`
	Failures    int     `json:"failures"`
	SuccessRate float64 `json:"success_rate"`
	MinMS       int64   `json:"min_ms"`
	MaxMS       int64   `json:"max_ms"`
	AvgMS       float64 `json:"avg_ms"`
	P50MS       int64   `json:"p50_ms"`
	P95MS       int64   `json:"p95_ms"`
}

// StatsBuffer is a thread-safe bounded rolling ring buffer of Sample entries.
type StatsBuffer struct {
	mu      sync.Mutex
	entries []Sample
	next    int
	full    bool
}

// NewStatsBuffer allocates a rolling buffer with bounded capacity.
// Values <= 0 fall back to a safe default of 128.
func NewStatsBuffer(capacity int) *StatsBuffer {
	if capacity <= 0 {
		capacity = 128
	}
	return &StatsBuffer{
		entries: make([]Sample, capacity),
	}
}

// Capacity returns the maximum number of retained samples.
func (b *StatsBuffer) Capacity() int {
	b.mu.Lock()
	defer b.mu.Unlock()
	return len(b.entries)
}

// Add appends a sample, overwriting the oldest entry when full.
func (b *StatsBuffer) Add(s Sample) {
	if s.Timestamp.IsZero() {
		s.Timestamp = time.Now().UTC()
	}
	if s.LatencyMS < 0 {
		s.LatencyMS = 0
	}
	b.mu.Lock()
	b.entries[b.next] = s
	b.next++
	if b.next >= len(b.entries) {
		b.next = 0
		b.full = true
	}
	b.mu.Unlock()
}

// Snapshot returns retained samples in chronological (oldest-to-newest) order.
func (b *StatsBuffer) Snapshot() []Sample {
	b.mu.Lock()
	defer b.mu.Unlock()
	if !b.full {
		out := make([]Sample, b.next)
		copy(out, b.entries[:b.next])
		return out
	}
	out := make([]Sample, len(b.entries))
	n := copy(out, b.entries[b.next:])
	copy(out[n:], b.entries[:b.next])
	return out
}

// Summary computes success rates and latency percentiles over retained samples.
func (b *StatsBuffer) Summary() StatsSummary {
	samples := b.Snapshot()
	if len(samples) == 0 {
		return StatsSummary{}
	}
	latencies := make([]int64, 0, len(samples))
	var sum int64
	var minMS int64 = math.MaxInt64
	var maxMS int64
	okCount := 0
	for _, s := range samples {
		if s.OK {
			okCount++
		}
		latencies = append(latencies, s.LatencyMS)
		sum += s.LatencyMS
		if s.LatencyMS < minMS {
			minMS = s.LatencyMS
		}
		if s.LatencyMS > maxMS {
			maxMS = s.LatencyMS
		}
	}
	sort.Slice(latencies, func(i, j int) bool { return latencies[i] < latencies[j] })
	n := len(samples)
	return StatsSummary{
		Count:       n,
		Successes:   okCount,
		Failures:    n - okCount,
		SuccessRate: math.Round((float64(okCount)/float64(n))*1000) / 1000,
		MinMS:       minMS,
		MaxMS:       maxMS,
		AvgMS:       math.Round((float64(sum)/float64(n))*100) / 100,
		P50MS:       percentile(latencies, 0.50),
		P95MS:       percentile(latencies, 0.95),
	}
}

func percentile(sorted []int64, p float64) int64 {
	if len(sorted) == 0 {
		return 0
	}
	idx := int(math.Ceil(p*float64(len(sorted)))) - 1
	if idx < 0 {
		idx = 0
	}
	if idx >= len(sorted) {
		idx = len(sorted) - 1
	}
	return sorted[idx]
}
