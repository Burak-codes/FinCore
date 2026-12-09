# FinCore financial invariants

These are independently stated project rules; original invariant IDs are retained.
They describe application/runtime-role controls, not protection from unrestricted database administrators.

| ID | Required behavior |
|---|---|
| INV-01 | Keep account balances nonnegative. |
| INV-02 | Commit both transfer legs and success atomically. |
| INV-03 | Preserve total funds during fee-free internal transfers. |
| INV-04 | Protect terminal financial history from direct mutation. |
| INV-05 | Accept only positive amounts with at most two decimal places. |
| INV-06 | Enforce unique transaction numbers. |
| INV-07 | A Failed outcome must not change funds. |
| INV-08 | Reject monetary precision loss and overflow. |
| INV-09 | Prevent concurrent lost updates and overspending. |
| INV-10 | Limit each requester/key to one financial effect. |
| INV-11 | Reject financial operations involving inactive accounts. |
| INV-12 | Reject a transfer to its own source account. |
| INV-13 | Open every account at zero funds. |
| INV-14 | Enforce role and account ownership scope. |
| INV-15 | Reconcile stored balances against successful movements. |
| INV-16 | Exclude Failed outcomes from realized monetary totals. |
| INV-17 | Success and Failed are terminal; do not persist a committed Pending record. |
| INV-18 | Use TRY only and no fees. |

Recorded evidence: [250-case verification](evidence/rebranding/test-verification.json).
See [current acceptance](acceptance-tests.md) and [architecture](architecture.md).
