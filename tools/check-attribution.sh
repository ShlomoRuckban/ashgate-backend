#!/bin/sh
# Usage: check-attribution.sh <what is checked> < text
# Fails when the text has a Co-Authored-By trailer or an AI attribution line (CLAUDE.md, "Rules").
grep -Eiq -e '^[[:space:]]*co-authored-by[[:space:]]*:' -e 'generated with \[?claude'
status=$?
# grep exits 1 for "no match"; anything else is a match (0) or an error (2+), and both must fail.
if [ "$status" -eq 1 ]; then
  exit 0
fi
if [ "$status" -eq 0 ]; then
  echo "error: $1 has a Co-Authored-By trailer or an AI attribution line. Remove it (CLAUDE.md, \"Rules\")." >&2
else
  echo "error: could not check $1 (grep exit $status)." >&2
fi
exit 1
