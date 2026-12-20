package rules

import (
	"os"
	"path/filepath"
	"testing"
)

func BenchmarkCatalogParseAndValidate(b *testing.B) {
	path := filepath.Join("..", "..", "rules", "catalog.json")
	raw, err := os.ReadFile(path)
	if err != nil {
		b.Fatal(err)
	}
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		if _, err := Parse(raw); err != nil {
			b.Fatal(err)
		}
	}
}

func BenchmarkCatalogExportPAC(b *testing.B) {
	path := filepath.Join("..", "..", "rules", "catalog.json")
	cat, err := Load(path)
	if err != nil {
		b.Fatal(err)
	}
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		_ = cat.ExportPACDomains()
	}
}
