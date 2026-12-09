# FinCore API contract

All product routes use /api/v1. Development exposes /swagger/index.html and
/swagger/v1/swagger.json; Production returns404 for Swagger. Default host presentation
is loopback5080; delivery configuration uses loopback5081 with no published DB port.

| Area | Routes and access |
|---|---|
| Login | POST auth/login; anonymous, bounded IP rate limit, generic authentication failure |
| Customers | POST/GET customers and PUT customers/{id}; Admin; GET customers/me is Customer-only |
| Accounts | POST accounts for Customer, POST customers/{id}/accounts for Admin; authenticated scoped reads |
| Account status | PATCH accounts/{id}/status; Admin |
| Finance | POST transactions/deposit, transactions/withdraw, transactions/transfer; Customer without Admin role |
| History | GET accounts/{accountId}/transactions and transactions/{id}; scoped visibility |
| Reporting | Account reports are scoped; system summary/statistics/daily/weekly/monthly require Admin |
| Reconciliation | GET reports/reconciliation; Admin, read-only |
| Health | GET health/live; DB-independent. Configured health/ready verifies DB identity/access |

JWT validation covers HS256 signature, issuer urn:yui:local, audience urn:yui:api,
expiry, subject and current database membership. Tokens last60minutes with30seconds
clock skew. Customer ownership is an application-level control. No refresh token or
public role-registration workflow is supplied.

Finance requires one Idempotency-Key header:1–128 ASCII letters/digits or ._:-.
Requests use required numeric amount, TRY currency, and account GUIDs; transfer uses
sourceAccountId and targetAccountId. Swagger documents number/decimal and numeric
example100. Extra JSON fields are rejected. Valid business conflicts may return409
with a recorded Failed outcome and no balance effect. Validation/auth failures do
not create financial history. Technical errors use sanitized ProblemDetails; unresolved
commit ambiguity may return503 and requires retrying with the same key.

History defaults to20records, max100, with deterministic UUID tie-breaking. Report
windows default to30calendar days, max366. Group caps are366daily/54weekly/13monthly.
Failed transfers are visible to the source customer/Admin, not the target customer;
foreign counterparty metadata remains redacted. Successful participants have scoped access.

Never expose tokens, login responses, credentials, connection strings or raw host logs
in screenshots. See [the presentation runbook](portfolio-screenshots.md).
