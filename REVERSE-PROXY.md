# Trusted reverse proxies

The API and Blazor Web application use the same explicit proxy policy.
Forwarding is disabled by default, including in Development. Direct HTTPS
hosting therefore needs no reverse-proxy settings. The API also enables
HSTS outside Development, matching the existing Web behavior.

For each application behind a TCP reverse proxy, configure its actual
immediate proxy address (examples are illustrative, not deployment values):

    ReverseProxy__Enabled=true
    ReverseProxy__KnownProxies=10.0.0.2
    ReverseProxy__ForwardLimit=1

Multiple addresses can be separated with semicolons. If fixed proxy IPs
are not available, use `ReverseProxy__KnownNetworks` with canonical CIDRs
separated by semicolons. Use only dedicated proxy subnets that cannot be
accessed by untrusted workloads. Universal networks are forbidden. Do not
trust a whole shared Docker network. Loopback must be explicitly trusted
if used. The limit defaults to one and can be raised to at most five only
when the actual trusted chain requires it.

Do not set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` or configure a second
forwarded-headers middleware. These applications only accept
`X-Forwarded-For` and `X-Forwarded-Proto`; host and path prefix are not
forwarded. Both accepted headers must contain matching hop counts. A peer
without a remote IP cannot forward headers. Unix-socket reverse proxies
are not supported by this trust policy.

At the public edge, terminate TLS and overwrite client-supplied forwarding
headers with the actual client address and request scheme. Additional trusted
hops must append both values consistently. Preserve the validated original
Host and configure `AllowedHosts` explicitly. Restrict direct access to the
backend listeners to the trusted proxy network; do not expose backend HTTP
ports to the Internet. Allow WebSocket upgrades for Blazor Server.

The framework processes forwarding right-to-left and stops at an untrusted
intermediate peer or the configured hop limit. Only resolved request scheme
and connection IP are used by application middleware; do not consume raw
forwarding headers elsewhere as trusted identity. This is not a distributed
rate limiter: the Web application makes server-to-server API calls, which
can still share one API client-IP partition. Rate-limiting architecture
requires separate review before multi-instance deployment.

Before production release, verify HTTP-to-HTTPS redirection at the edge,
HSTS on HTTPS responses, spoofed headers from direct clients, the actual
resolved client address, proxy chain behavior and Blazor WebSocket
connectivity. The in-process middleware tests do not test a real proxy or
TLS termination. No database changes are required.
