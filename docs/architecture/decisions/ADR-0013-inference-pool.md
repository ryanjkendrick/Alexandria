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
   web process routes each request to an instance serving the requested profile, balances load and
   pins streams (conversation affinity for prompt-cache reuse is a later optimisation). Profiles
   remain the user-facing unit.

## Decision

Option 3. The inference host supervises `llama-server` instances and owns a **per-instance
scheduler** with priority classes, because the slots live there; the web process gains a pool
manager and router. A **profile is one exact model identity**: model file hash, per-slot context
length, KV-cache type and generation settings, since each of these changes answers. An instance
either serves a profile or it does not; the same profile is **never** served at a different
quantisation, context or KV type anywhere, because answers would then depend on which instance took
the request. A cheaper, larger or longer-context variant is its own profile. Users select a profile
per message from those that at least one project in the conversation's scope allows and that they
are allowed to use; projects that forbid the chosen profile are excluded from that message's
retrieval and history and listed to the user. A general conversation, added by
[ADR-0018](ADR-0018-general-chat.md), chooses instead from the built-in, verified
profiles its site lists for general chat.

Hosts are trusted like the web process, because almost every prompt they receive contains retrieved
passages. Registration is by **per-host client certificate** only, a new host is disabled until an
administrator approves it (which binds its address), and a host belongs to exactly one site.

## Consequences

- A host runs any number of instances, each one loaded model pinned to a device list; several
  instances of the same profile on one host are allowed (for example one per discrete GPU), as is
  a single instance split across GPUs. The bundled `llama-server` is the dynamic-backend build so
  that one host can place instances on CUDA, Vulkan (including an integrated GPU) and CPU devices
  at once.
- Capacity for a profile is the sum of free slots across instances serving it; admission is
  decided by each instance's scheduler (so the web process and the worker cannot overcommit a
  slot), queues are per profile and priority class, and every embedding instance reserves a slot
  for interactive query embeddings.
- Routing sends a request to the least-loaded instance serving the profile; because per-slot
  context is part of the profile identity, every instance fits the same prompt, and a stream is
  pinned to one instance. Conversation-affinity routing for prompt-cache reuse is deferred, and the
  prompt layout (passages after history) is specified so it will work when added.
- Class and profile do not make the pool fair between people. Within a profile and class the
  router serves principals in turn and caps what one principal may have in flight and waiting, so
  one script holding a token cannot occupy every slot of a profile.
- Each site has one **active** embedding space; a model change creates a **warming** space that is
  backfilled while an instance keeps serving the active space for query embeddings, and cut-over is
  an explicit step once every embeddable source (rule G-5 in
  [convergence-rules.md](../convergence-rules.md#derived-data)) is embedded in the new space.
- The embedding profile may be placed on a discrete GPU, the CPU (the default) or, opt-in after
  measurement, the integrated GPU. Any instance claiming an embedding space must reproduce the
  space's probe vectors within tolerance at registration and after engine upgrades, in a check the
  **web process runs through the router** (a host never reports its own result); that check, not
  the device or file, is what makes vectors comparable, and it is the same mechanism a future NPU
  instance kind (ONNX Runtime) would pass. A peer's embedding reconciler embeds locally whatever
  this site stops providing after a cut-over, so no site waits on another indefinitely.
- Project model policies cover embedding and rerank profiles as well as chat, so a restricted
  project's text never reaches an embedding server its allow-list does not name.
- A layout that serves a different profile (the long-context variant of a model is a different
  profile) changes what projects and conversations can use; the layout switch lists the affected
  allow-lists and defaults and offers to add the new profile or keep one instance of the old.
- A host accepts only the web process's client certificate; internal tools go through the web
  process's API so that policy is enforced where the policy tables are. Each `llama-server` binds
  to loopback with a per-instance API key and no slot-inspection endpoint.
- Hosts can differ in hardware and in which profiles they serve; the dashboard shows the matrix of
  hosts, instances and profiles and the health of each.
- External OpenAI-compatible profiles cannot be hash-verified, are marked unverified, and are
  excluded from project allow-lists by default.
- Model files must be present on each host serving a profile; distribution is by the model import
  command, not automatic.
- A host failure degrades capacity for its profiles rather than the assistant as a whole; a
  profile with no healthy host is reported as unavailable with the alternatives listed.
- Two sites may run different pools; the pool is site-local state and does not replicate.
