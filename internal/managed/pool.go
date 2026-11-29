package managed

import (
	"context"
	"crypto/ecdsa"
	"strings"
)

type poolContextKey struct{}

// PaidPool requests only owner-configured provider exits. It is part of the
// signed audience, so changing a route selector invalidates the device proof.
func PaidPool(ctx context.Context) bool { value, _ := ctx.Value(poolContextKey{}).(bool); return value }
func WithPaidPool(ctx context.Context) context.Context {
	return context.WithValue(ctx, poolContextKey{}, true)
}
func SignPaid(key *ecdsa.PrivateKey, audience, method, target string) (string, error) {
	return paidProof(Sign(key, audience+"#paid", method, target))
}

// SignPaidUsing signs paid-pool requests using a platform-backed device key.
func SignPaidUsing(signer ProofSigner, audience, method, target string) (string, error) {
	return paidProof(SignUsing(signer, audience+"#paid", method, target))
}

func paidProof(proof string, err error) (string, error) {
	if err != nil {
		return "", err
	}
	return "Dagami-Paid " + strings.TrimPrefix(proof, "Dagami "), nil
}
