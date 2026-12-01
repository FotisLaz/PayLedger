# 0001: Money as minor units

## Status

Accepted

## Context

Every amount in the ledger has to add up exactly. Reconciliation checks that an account's balance equals the sum of its entries and that each transaction sums to zero, so a single rounding error breaks the proof. I looked at three ways to store amounts: `double`, `decimal`, and a `long` count of minor units (cents) next to an ISO 4217 currency code.

## Decision

I store amounts as `long` minor units plus a `char(3)` currency code. In code, `Money` pairs the two and refuses to add or subtract different currencies. Arithmetic is `checked`, so an overflow throws instead of wrapping. Entries are signed: a debit is negative, a credit is positive, and a transaction's entries must sum to exactly 0.

`double` lost straight away, because 0.1 + 0.2 is not 0.3 in binary floating point. `decimal` is exact for these values, but it allows fractions of a cent, maps to `decimal(18,2)` style columns whose scale I would have to keep in sync with each currency, and is slower to sum. A `long` of cents tops out at about 92 quadrillion euros, which is far more than this project needs.

## Consequences

- Sums and comparisons are plain integer operations in C# and in SQL, and they are exact.
- Formatting needs to know the currency's exponent (2 for EUR and USD, 0 for JPY). That belongs in the API and UI layer, not in the ledger.
- Splitting an amount (fees, interest) needs an explicit rounding rule at the point where it happens, which is where I want that decision anyway.
- No FX: each account has one currency, and a transaction with mixed currencies is rejected.
