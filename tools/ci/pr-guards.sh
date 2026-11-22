#!/usr/bin/env bash
# Guards on what one pull request may change together. Run by the pr-guards workflow, from the
# copy on the base branch, and runnable by hand:
#
#   tools/ci/pr-guards.sh <base> [<head>]      e.g. tools/ci/pr-guards.sh origin/develop
#
# The rule (section 4 of docs/implementation-plan.md, decision 14): whoever writes production
# code must not be able to change, in the same pull request, anything that judges it. So a pull
# request that changes production code may change, besides that code, only what is on the short
# list below. Everything else (specification tests, the test catalogue, the gate file, the
# meta-test, architecture tests, project and build files, the CI definition, design documents)
# changes in a pull request of its own.
#
# It executes nothing from the pull request: it only reads the list of changed paths and one diff.
set -euo pipefail

base="${1:?usage: pr-guards.sh <base> [<head>]}"
head="${2:-HEAD}"

# --no-renames: a moved file shows both its old and its new path, so a move cannot hide one.
changed="$(git diff --no-renames --name-only "${base}...${head}")"

is_build_file() {
  printf '%s' "$1" | grep -qiE '(\.csproj|\.props|\.targets|\.slnx?|(^|/)packages\.lock\.json)$'
}

# Production code: anything under src/ that is not a project or build file.
code=""
while IFS= read -r path; do
  [ -z "${path}" ] && continue
  if printf '%s' "${path}" | grep -qiE '^src/' && ! is_build_file "${path}"; then
    code="${code}${path}"$'\n'
  fi
done <<< "${changed}"

if [ -z "${code}" ]; then
  echo "This pull request changes no production code; nothing to keep apart."
  exit 0
fi

failed=0
not_allowed=""
exceptions=""

while IFS= read -r path; do
  [ -z "${path}" ] && continue
  lower="$(printf '%s' "${path}" | tr '[:upper:]' '[:lower:]')"
  case "${lower}" in
    src/*)
      if is_build_file "${path}"; then not_allowed="${not_allowed}${path}"$'\n'; fi
      ;;
    tests/pending-cases.txt)
      ;;
    docs/implementation/*)
      ;;
    tests/*/architecture/*-exceptions.txt)
      exceptions="${exceptions}${path}"$'\n'
      ;;
    tests/alexandria.testing/*|tests/*/spec/*|tests/*/architecture/*|*/cataloguemetatests.cs|*/testassemblies.cs)
      not_allowed="${not_allowed}${path}"$'\n'
      ;;
    tests/*.cs)
      ;;
    *)
      not_allowed="${not_allowed}${path}"$'\n'
      ;;
  esac
done <<< "${changed}"

if [ -n "${not_allowed}" ]; then
  echo "::error::This pull request changes production code under src/ together with files that judge or build it. Besides the code, such a pull request may change only: test source files outside Spec, Architecture and Alexandria.Testing; removals from tests/pending-cases.txt; exception lists of architecture tests; and docs/implementation. Move these to a pull request of their own:"
  printf '%s' "${not_allowed}"
  failed=1
fi

added="$(git diff --no-renames "${base}...${head}" -- tests/pending-cases.txt | grep -E '^\+[^+]' | grep -vE '^\+[[:space:]]*(#.*)?[[:space:]]*$' || true)"
if [ -n "${added}" ]; then
  echo "::error::A pull request that changes production code may remove entries from tests/pending-cases.txt but not add or alter them. Entries are added with the specification tests they belong to."
  printf '%s\n' "${added}"
  failed=1
fi

if [ -n "${exceptions}" ]; then
  echo "::warning::This pull request changes an exception list of an architecture test together with production code. That is allowed, and the reviewer must read each new exception and its reason:"
  printf '%s' "${exceptions}"
fi

if [ "${failed}" -ne 0 ]; then
  exit 1
fi
echo "This pull request keeps production code apart from what judges it."
