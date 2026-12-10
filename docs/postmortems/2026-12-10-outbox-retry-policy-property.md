# Invalid outbox retry settings hid their validation message

## What happened

This never failed for anyone. I found it while fixing the same problem in `DepositRecoveryOptions` in PR #19, and checked whether `OutboxOptions` had it too. It did, since Step 6. With `Outbox:RetryMaxDelay` below `Outbox:RetryBaseDelay`, startup should stop with `Outbox:RetryMaxDelay must be at least the base delay.` Instead it stopped with `TargetInvocationException`, wrapping `ArgumentOutOfRangeException: maxDelay ('00:05:00') must be greater than or equal to '00:10:00'`, which names no setting. `MaxAttempts=0` and `RetryBaseDelay=00:00:00` failed the same way, and their `[Range]` messages never showed up either. I reproduced all three on main with a new startup test before changing anything.

## Root cause

`OutboxOptions` had a computed property, `RetryPolicy => new DeliveryRetryPolicy(MaxAttempts, RetryBaseDelay, RetryMaxDelay)`. `ValidateDataAnnotations` runs before the custom `Validate` rules and reads every public property through reflection, including this one. The `DeliveryRetryPolicy` and `ExponentialBackoff` constructors throw on exactly the values the validators are there to report, so the exception escaped the options factory before any `OptionsValidationException` could be built.

## Fix

`RetryPolicy` is now a method, the same pattern `DepositRecoveryOptions` uses since PR #19. Validation no longer reads it, and the dispatcher calls `RetryPolicy()`. All three settings now stop startup with an `OptionsValidationException` that names the key.

## Prevention

- A unit test finds every `*Options` class in the Api, Infrastructure, Web and FakeProvider assemblies and fails if a public property has no compiler backing field, so a computed property can't come back unnoticed. I checked it the other way too: adding `public TimeSpan Doubled => Interval * 2;` to `ReconciliationOptions` fails it with `ReconciliationOptions.Doubled`, and main's `OutboxOptions` fails it with `OutboxOptions.RetryPolicy`.
- Startup tests cover each outbox retry rule, like the ones PR #19 added for deposit recovery.
- I checked the other options classes by hand. Only `OutboxOptions` had a computed property.
