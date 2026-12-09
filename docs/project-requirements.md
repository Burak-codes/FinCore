# FinCore — independent project requirements

This document describes this portfolio implementation in original project language.
It is not a reproduction of a third-party brief or a claim of third-party endorsement.

## Product scope

Provide a local, synthetic TRY account system with administrator-managed customer
records and customer-authorized financial operations. Support multiple accounts,
account visibility controls, status changes, financial history, calendar reports and
read-only reconciliation. No real bank, payment network or customer data is involved.

## Financial behavior

Use exact positive monetary values with two-decimal precision and explicit overflow
rejection. Accounts begin active with zero funds. Reject self-transfers and operations
on inactive accounts. Transfer both sides and persist the outcome atomically. Prevent
negative balances, lost updates and duplicate financial effects during concurrency.

Bind an idempotency key to its authenticated requester and canonical request payload.
Preserve successful and valid business-rejection outcomes. Restrict retry to identified
server aborts; verify ambiguous commit outcomes rather than blindly submitting again.
Terminal records are protected and reports count only successful monetary effects.

## Access and read models

Validate JWTs and current role membership. Customers may act only within their scope;
administrators manage customers and account status but cannot initiate finance.
Provide filtered, deterministic, bounded history and Istanbul-calendar reports.
Use consistent read-only snapshots for reporting and reconciliation without correcting data.

## Technical and verification requirements

Use ASP.NET Core10, PostgreSQL18, EF Core/Npgsql and a four-layer modular monolith.
Keep dependencies pinned. Expose documented REST contracts and controlled errors.
Separate runtime/migration identities and check fixed environment identity before use.
Supply meaningful unit/integration tests, migration artifacts, container configuration
and operator documentation. No automatic schema migration, destructive setup repair,
public Swagger exposure or secret-bearing configuration is part of a quick start.

The51 criteria in acceptance-tests.md track implementation and evidence. The current
45MET/6UNVERIFIED assessment is preserved; clean installation/deployment and performance
remeasurement have not been completed as part of this publication preparation.
