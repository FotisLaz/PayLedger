# The provider report ignored charge ids

## What happened

This never failed for anyone. An external review of main asked whether the Admin provider report flags a deposit whose charge id differs from the provider's charge for the same reference. It didn't. I reproduced two cases on main with new tests, and the report called both of them consistent:
- Our deposit succeeded on `ch_A`, and the provider lists only `ch_B`, also succeeded, with the same amount.
- Our deposit is Pending with `ch_A`, older than 5 minutes, and the provider lists `ch_B` as pending.

In the second case the resolver ignores `ch_B` for good, because its id doesn't match ours, and nothing else would ever show it.

## Root cause

The report matches both sides by reference, which is our deposit id, and then only compared amount, currency and status. The charge id wasn't compared, and the report item had one `ChargeId` field that meant the provider's id in some lists and ours in `MissingAtProvider`. So a matched item couldn't even show both ids.

## Fix

The item now has `OurChargeId` and `ProviderChargeId`, each null when that side has none. The report has a new `ChargeIdMismatches` list, which `IsConsistent` includes. A deposit lands there when it has a charge id and the provider's charge for its reference has another one. This applies at any age, because our id only ever comes from the provider's own answer for this reference. `ChargeId` was renamed rather than kept, because the endpoint was two days old and no client read it.

## Prevention

- `Charge_with_another_charge_id_for_the_same_reference_is_reported` and `Pending_deposit_and_a_pending_charge_with_another_charge_id_are_reported` both failed on main.
- Each id field now has one meaning, so a future comparison can't mix up whose id it is reading.
