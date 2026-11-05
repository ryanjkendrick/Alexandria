# ADR-0014: Id-based page URLs; no slug uniqueness

**Status:** Accepted
**Date:** 2026-11-05

## Context

Wiki products traditionally address pages by a path of slugs, which requires every slug to be
unique among its siblings. With two writable sites, uniqueness becomes a replicated projection: a
rule has to decide which of two concurrently created or renamed pages keeps the slug. Review showed
that any such rule flips live URLs on unrelated events: moving a page into a folder where its older
slug beats a sibling's renames the sibling; a page displaced to the root by the tree-cycle rule
steals a root slug; an undelete reclaims a slug from a newer page. Each flip breaks bookmarks and
citations.

## Options considered

1. **Slug uniqueness as a projection** (lowest-HLC owner keeps the slug, others suffixed). Converges,
   but URLs change under users for reasons they cannot see.
2. **Slug uniqueness ranked by arrival at the (parent, slug) position.** Fewer flips, more rules,
   still some.
3. **Id-based URLs** (`/p/{id}/{slug}`), where the slug is cosmetic and need not be unique. The id
   resolves the page; the slug is corrected by redirect if it has changed.

## Decision

Option 3 for pages. Project keys remain unique, because they are few, chosen deliberately and
rarely renamed; their projection rule stays.

## Consequences

- No slug projection, no suffixing, no URL flips from moves, cycles, undeletes or conflict
  resolution. Citations and bookmarks stay valid across all of them.
- Wiki links (`[[Page Title]]`) resolve by title within the project at render time; ambiguous
  titles show a chooser rather than failing.
- URLs are longer and carry an identifier; the id is a UUID v7, shown base32-encoded.
- Two pages with the same title under one parent are allowed; the tree view disambiguates by
  showing the last-edited date, and the editor warns on creation.
