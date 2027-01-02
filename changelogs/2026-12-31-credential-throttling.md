# Guessing the Admin Token or an MCP Key Is Throttled Everywhere

**Date:** 2026-12-31
**Version:** 3.3.0
**Security advisory:** [GHSA-86ph-39f8-pp6j](https://github.com/MarimerLLC/adjutant/security/advisories/GHSA-86ph-39f8-pp6j), found, reported and fixed by [KifoPL](https://github.com/KifoPL)

---

## What changed

- **Wrong admin tokens on the REST API (`/admin/*`) are limited** to 10 a minute per client address.
  Before, only the console sign-in had a limit.
- **Wrong MCP keys and OAuth tokens are limited** to 30 a minute per client address. The existing limit
  counts per key, so each wrong key got a fresh one. Requests with a valid credential do not count, and
  the same wrong credential counts once a minute.
- **An IPv6 client counts by its /64 network** in all limits per client address, except on Tailscale,
  where devices share a network.
- **`X-Forwarded-For`, `X-Forwarded-Proto` and `X-Forwarded-Host` are read only from trusted proxies**: the same host, and
  the addresses in the new setting `Adjutant:Network:TrustedProxies`. Before, any client could choose
  the address that the limits count by.
- **`k8s/secret.yaml` no longer has `changeme` as a working admin token.** Without a token of your own,
  the server generates one.

## Upgrade notes

- **Behind a reverse proxy on another host or in another container, set
  [`Adjutant:Network:TrustedProxies`](../docs/configuration.md#reverse-proxies).** Without it, all
  clients of the proxy share one rate limit, so one of them can block the others, and the server sees
  plain HTTP, so MCP OAuth stops working. The server logs a warning with the address to add. `k8s/deployment.yaml` sets it to
  `10.42.0.0/16`, the k3s default; change it if your pod network differs.
- **If you applied `k8s/secret.yaml` without changing it, your admin token is `changeme`.** Set your own,
  or let the server generate one: apply the new `k8s/deployment.yaml` (or add `optional: true` to the
  `admin-token` reference in yours), then remove the key from the Secret and restart. With the old
  manifest, the pod does not start without the key.
