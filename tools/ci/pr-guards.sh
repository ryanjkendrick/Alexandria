#!/usr/bin/env bash
# Guards on what one pull request may change together. Run by the pr-guards job of the CI
# workflow, and runnable by hand:
#
#   tools/ci/pr-guards.sh <base-ref>        e.g. tools/ci/pr-guards.sh origin/develop
#
# The rules come from section 4 of docs/implementation-plan.md. They exist so that the person
# or agent who writes production code cannot also change what judges it.
set -euo pipefail

base="${1:?usage: pr-guards.sh <base-ref>}"
changed="$(git diff --name-only "${base}...HEAD")"
failed=0

matching() { printf '%s\n' "${changed}" | grep -E "$1" || true; }

fail() {
  echo "::error::$1"
  shift
  printf '%s\n' "$@"
  failed=1
}

src="$(matching '^src/')"

if [ -n "${src}" ]; then
  spec="$(matching '^tests/(.+/)?Spec/')"
  if [ -n "${spec}" ]; then
    fail "Specification tests change in a pull request of their own. This one changes files under a Spec directory in tests/ and files under src/. Split it in two." "${spec}"
  fi

  judges="$(matching '^(tests/Alexandria\.Testing/|tests/gate\.txt$|tests/(.+/)?CatalogueMetaTests\.cs$|tests/(.+/)?Architecture/.+\.cs$|tools/ci/|\.github/)')"
  if [ -n "${judges}" ]; then
    fail "The catalogue, the gate file, the meta-test, the architecture tests and the CI definition change in a pull request of their own, not together with src/." "${judges}"
  fi

  added="$(git diff "${base}...HEAD" -- tests/pending-cases.txt | grep -E '^\+[^+]' | grep -vE '^\+[[:space:]]*(#.*)?$' || true)"
  if [ -n "${added}" ]; then
    fail "A pull request that changes src/ may remove entries from tests/pending-cases.txt but not add them. Entries are added with the specification tests they belong to." "${added}"
  fi
fi

if [ "${failed}" -ne 0 ]; then
  exit 1
fi
echo "This pull request keeps production code apart from what judges it."
