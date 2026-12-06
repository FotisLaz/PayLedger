# blazor.web.js missing from the web image

## What happened

In the compose stack (the web image, `ASPNETCORE_ENVIRONMENT=Production`), the browser got a 404 for `_framework/blazor.web.js`. No page became interactive: MudSelect didn't open and the transfer form couldn't be used. A manual check in a browser found it. The Step 8 smoke test missed it because it only checked the HTML.

Reproduced with curl in the plsmoke stack. The login page references 6 scripts and stylesheets. 5 returned 200, and `_framework/blazor.web.js` returned 404. It was also the only one without a fingerprint, so `@Assets[...]` had found no entry for it.

## Root cause

The Dockerfile restores from the csproj alone, before it copies the sources, and then publishes with `--no-restore`. In .NET 10, `blazor.web.js` ships in the implicit package `Microsoft.AspNetCore.App.Internal.Assets`. SDK 10.0.404 only adds that package when `RequiresAspNetWebAssets` is true, and it sets that only if the project's Content has `.razor` files (`Microsoft.NET.Sdk.Web.ProjectSystem.targets`, line 103). At restore time in the image there were none, so the package was never restored.

The evidence:
- The image's `PayLedger.Web.staticwebassets.endpoints.json` had 30 routes and none under `_framework`, and there was no `wwwroot/_framework` folder.
- The local build's manifest had `_framework/blazor.web.js` and its fingerprinted and compressed routes.
- `obj/project.assets.json` in the image's build stage had no `Microsoft.AspNetCore.App.Internal.Assets`. The local one had version 10.0.15.

The tests didn't catch it because bUnit and WebApplicationFactory run from the local build, where restore saw the `.razor` files. CI built the image but never ran it.

## Fix

`PayLedger.Web.csproj` sets `RequiresAspNetWebAssets` to true, so a restore from the csproj alone pulls the package, and the Dockerfile keeps its cached restore layer. After the fix, the build stage has the package at 10.0.15, the published manifest has the `blazor.web` routes, and in plsmoke every script and stylesheet on `/login` and `/` returns 200. `POST /_blazor/negotiate` returns 200 with a connection id.

## Prevention

- `tools/smoke/check-web-assets.sh` fetches every script and stylesheet that the given pages reference and fails unless each one returns 200. Against the old image it exited 1 on `blazor.web.js`.
- CI now runs the published web image and runs that script on `/login`, which needs no API. The same commands failed against the old image before the fix.
- Compose smoke tests run the script on `/login`, and on `/` with a signed-in cookie jar, instead of checking the HTML alone.
- A WebApplicationFactory test can't catch this, because it runs from the build output, where restore saw the `.razor` files. Only the published image shows the problem.
