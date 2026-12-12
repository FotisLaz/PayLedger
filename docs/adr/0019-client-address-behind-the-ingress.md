# 0019: The client's address behind the ingress

## Status

Accepted

## Context

The API allows 10 logins a minute per address. In Azure every request arrives from an ingress, and every dashboard login arrives from the Web app, so all users would share one limit (the gap ADR 0011 left open). The real address is in `X-Forwarded-For`, which anyone can write.

## Decision

Both apps run the forwarded headers middleware first in the pipeline and believe only the networks listed in `ReverseProxy:TrustedNetworks`. The list is empty by default, and then no header is read at all. That case needs its own code, because the middleware trusts everyone when its lists are empty.

On a login the Web app sends the browser's address to the API as `X-Forwarded-For`. Each ingress adds the address it saw at the right end. So the Web app reads one entry and the API two: the Web app's own address and the browser's. Whatever the caller wrote stays further left and is never read.

The middleware checks every hop. So the network has to hold both the ingress and the Web app's replica, or the API stops at the Web app's address. I use `100.100.0.0/16`, and that's an assumption: Microsoft [lists it as reserved](https://learn.microsoft.com/en-us/azure/container-apps/custom-virtual-networks) by Container Apps, but doesn't say that requests come from it.

Limiting per user name lost because anyone could lock out a known user. A shared secret header between Web and API lost because the network already separates them: the API has no public address.

## Consequences

- In Azure each browser gets its own login limit. In Compose the shared limit stays, because Docker Desktop shows every browser as one address anyway.
- With the wrong network everyone shares one limit, as before. It doesn't allow spoofing. The app then logs "Unknown proxy" with the address it didn't trust. If that's the ingress in front of the Web app, the Web smoke run fails too, because HSTS is missing. The API's side isn't covered by a smoke run, so `docs/deploy.md` has a check for the first deploy.
- Everything inside the Container Apps environment is trusted to say who the caller is. Only our three apps and two jobs run there.
