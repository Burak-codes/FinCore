# FinCore performance evidence boundary

The retained current suite verifies financial correctness under controlled concurrent
HTTP requests.100 HTTP requests do not imply100 simultaneous physical PostgreSQL sessions
or a production capacity figure. Pools and barriers are bounded by the test harness.

A100,000-record local workload was measured earlier in development, but was not rerun
after rebranding or for this publication tree. Private historical raw records are not
part of this public snapshot. No current throughput, SLA or production latency claim
is made from them. REQ-T15 remains UNVERIFIED for current performance remeasurement.

The separate tools/FinCore.Performance project is retained unchanged. Running it writes
synthetic data and requires its own explicit scope, fixed-target checks and resource
approval. Do not reset/reseed a populated environment for a screenshot.
