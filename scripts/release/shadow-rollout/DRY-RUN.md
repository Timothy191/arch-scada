# Shadow Kit Dry-Run Evidence

Date: 2026-12-02
Dataset: synthetic local CSV, 1,000 operations. **This is a dry run, not the
seven-day production shadow window.**

## Seeded mismatch

```text
Operations: 1000
Matched: 999
Mismatched: 1
Match: 99.90%
Required: 100.00% on >= 1000

| operation_id | shadow | manual |
|---|---|---|
| op-0000 | NON_BILLING | BILLING |

GATE=FAIL
```

Exit code: 1.

## Clean set

```text
Operations: 1000
Matched: 1000
Mismatched: 0
Match: 100.00%
Required: 100.00% on >= 1000

GATE=PASS
```

Exit code: 0.

## Tracker smoke

Two distinct operations recorded durably:

```json
{
  "count": 2,
  "days": {
    "2026-12-02": 2
  }
}
```
