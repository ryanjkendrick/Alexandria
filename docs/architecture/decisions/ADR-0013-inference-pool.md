# ADR-0013: Any number of inference hosts per site, routed by profile

**Status:** Accepted
**Date:** 2026-10-31

## Context

The original design assumed one inference host per site. Deployments will have mixed hardware: a
pair of consumer GPUs here, a workstation card there, perhaps a CPU-only box that can serve a
small model. Operators want to add capacity by adding machines, run the same model on two hosts
for throughput, and offer a larger model on the one host that can hold it. Users want to choose
which model answers a given prompt.

## Options considered

1. **One host per site**, scale by buying a bigger host. Simple, but caps capacity at one machine
   and makes the host a single point of failure for the assistant.
2. **An external gateway** (a third-party router in front of several engines). Another service to
   run offline, another licence to check, and it knows nothing about Alexandria's profiles,
   permissions or conversations.
3. **A pool of inference hosts managed by the web process.** Hosts register and heartbeat; the
   web process routes each request to a host serving the requested profile, balances load, pins
   streams, and prefers conversation affinity for prompt-cache reuse. Profiles remain the
   user-facing unit.

## Decision

Option 3. The inference host stays a simple supervisor of `llama-server` instances; the web
process gains a pool manager and router. A **profile is one exact model identity** (model file
hash plus generation settings). A host either serves a profile or it does not; the same profile is
**never** served at different quantisations on different hosts, because answers would then depend
on which host took the request. A cheaper or larger variant is its own profile. Users select a
profile per message from those they are allowed to use.

## Consequences

- Capacity for a profile is the sum of free slots across hosts serving it; admission control and
  queue position are per profile.
- Routing prefers the host that served the previous turn of the conversation (prompt-cache
  locality), then the host with the most free slots; a stream is pinned to one host.
- Hosts can differ in hardware and in which profiles they serve; the dashboard shows the matrix of
  hosts and profiles and the health of each.
- Embedding profiles are stricter: every host serving one must serve the same embedding space,
  checked at registration.
- Model files must be present on each host serving a profile; distribution is by the model import
  command, not automatic.
- A host failure degrades capacity for its profiles rather than the assistant as a whole; a
  profile with no healthy host is reported as unavailable with the alternatives listed.
- Two sites may run different pools; the pool is site-local state and does not replicate.
