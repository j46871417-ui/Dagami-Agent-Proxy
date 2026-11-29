package portable

import (
	"os"
	"path/filepath"
)

const UsageNotice = "Dagami Agent Proxy предоставляется как есть (As Is). Работа в вашей сети и техническая поддержка сообщества и автора не гарантируются."

func TermsAccepted(dir string) bool {
	info, err := os.Stat(filepath.Join(dir, "first-run-v1.accepted"))
	return err == nil && info.Mode().IsRegular()
}
func AcceptTerms(dir string) error {
	if err := os.MkdirAll(dir, 0700); err != nil {
		return err
	}
	f, err := os.OpenFile(filepath.Join(dir, "first-run-v1.accepted"), os.O_WRONLY|os.O_CREATE, 0600)
	if err != nil {
		return err
	}
	return f.Close()
}
func (c *Controller) TermsAccepted() bool { return TermsAccepted(c.dir) }
func (c *Controller) AcceptTerms() error  { return AcceptTerms(c.dir) }
