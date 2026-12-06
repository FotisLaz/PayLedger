# HTML status pages lost behind the BFF branch

## What happened

Step 8b added `/bff` endpoints that answer errors with ProblemDetails, so I split the status pages in `Program.cs` with two `UseWhen` branches: one for `/bff`, and one for everything else with the existing `UseStatusCodePagesWithReExecute("/status/{0}")`. A review of the BFF asked for a test that a missing page still gets the HTML status page. The test failed: `GET /no-such-page` returned 404 with no body and no content type.

The images showed the same. Main's web image answered `/no-such-page` with 404, `text/html` and "There's no page at this address." The Step 8b image answered 404 with an empty body. It never reached main, because the PR was still a draft.

## Root cause

`UseStatusCodePagesWithReExecute` re-executes the pipeline with the endpoint cleared, and it only routes again if the builder has the app's global route builder. In .NET 10 `StatusCodePagesExtensions` checks `app.Properties` for that key and only then wraps the re-execute with `RerouteHelper.Reroute`. But `WebApplication`'s `IApplicationBuilder.New()`, which `UseWhen` uses to build a branch, removes it: `newBuilder.Properties.Remove(GlobalEndpointRouteBuilderKey); // Remove the route builder so branched pipelines have their own routing world`. Inside my branch the re-execute to `/status/404` ran without routing, found no endpoint and ended as an empty 404.

No test covered it. The existing tests check pages that exist and the BFF's own error bodies, never the HTML status page.

## Fix

`UseStatusCodePagesWithReExecute` is back at the top level, where it has routing. The `/bff` branch runs after it, switches that middleware off for its own requests through `IStatusCodePagesFeature.Enabled = false`, and adds its own `UseStatusCodePages` that writes ProblemDetails. On the rebuilt image `/no-such-page` is 404 `text/html` with the status page and no `no-store`. `/bff/no-such-endpoint` is 404 `application/problem+json` with `no-store`.

## Prevention

- `PageTests.Missing_page_outside_the_bff_still_gets_the_html_status_page` checks the HTML status page and that it has no `no-store`. It failed before the fix.
- `BffTests.Unknown_bff_path_returns_404_problem_not_an_html_page` checks that `/bff` still gets ProblemDetails where no endpoint matches, the one case both status page middlewares see.
- A comment at the `UseStatusCodePagesWithReExecute` call in `Program.cs` says why it must not go in a branch.
