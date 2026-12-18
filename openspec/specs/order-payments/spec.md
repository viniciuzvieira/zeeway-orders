# order-payments Specification

## Purpose

Keep order and payment records consistent across retries, gateway outages and asynchronous confirmations, and verify their behavior before promoting a release.

## Requirements

### Requirement: Durable order creation
The service SHALL create the order and payment intent atomically and enforce a unique idempotency key.

#### Scenario: Concurrent retries
- **WHEN** callers submit the same normalized order with the same key concurrently
- **THEN** all successful responses identify one order and the gateway observes at most one charge

#### Scenario: Conflicting retry
- **WHEN** a caller changes the payload for a used key
- **THEN** the API returns a 409 problem

### Requirement: Authenticated terminal events
The service SHALL verify HMAC-SHA256 over raw request bytes and persist a single terminal transition per order.

#### Scenario: Duplicate or contradictory confirmations
- **WHEN** valid confirmations are repeated or arrive out of order
- **THEN** the first accepted terminal state stays final and at most one OrderPaid message is recorded

### Requirement: Operable delivery
The service SHALL expose paginated status queries, health probes, traces and metrics, and run with a single Compose invocation.

#### Scenario: Promotion
- **WHEN** a pull request targets main
- **THEN** verification requires the staging branch in the same repository and a successful end-to-end payment with the containerized stack
