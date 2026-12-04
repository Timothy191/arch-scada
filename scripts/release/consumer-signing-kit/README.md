# Consumer Signing Kit

1. Copy `dedup-schema.sql` into the consumer service's migrations.
2. Copy `integration-test-template.py` and replace the fake provider with the
   real billing client; keep the dedup-before-effect and monotonic-state tests.
3. Run `sign-contract.sh` with the five `CONSUMER_*` environment variables.
   It writes a filled contract copy and prints its SHA-256.
4. The consumer owner fills exactly one line in `SIGN-OFF.md`.

Nothing in this kit signs on the consumer's behalf.
