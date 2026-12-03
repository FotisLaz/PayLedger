# Invalid paging cursor returned 500

## What happened

`GET /api/v1/accounts?cursor=!!!!` returned 500 instead of 400. The bug was there since Step 2. I found it while writing unit tests for the cursor codec in Step 4, when a cursor with characters outside the base64url alphabet threw instead of returning false. No data was affected. A client only got a 500 with a ProblemDetails body and no stack trace.

## Root cause

`CursorCodec.TryDecode` relied on `Base64Url.TryDecodeFromChars` returning false for bad input. It only returns false when the destination buffer is too small. For characters outside the alphabet it throws `FormatException`. The integration test used `not-a-cursor`, which happens to be all valid base64url characters, so it only exercised the length check.

## Fix

The codec now calls `Base64Url.IsValid(value, out decodedLength)` first and checks that the decoded length is exactly 24 bytes before decoding. Both the accounts list and the new history endpoint return 400 for `cursor=!!!!`.

## Prevention

- Unit tests for the codec cover bad characters, a wrong length and out-of-range ticks.
- The invalid-paging theories for both endpoints include a cursor with characters outside the alphabet.
- When a `Try*` API is used to validate user input, I check its docs for what it throws, not just what it returns.
