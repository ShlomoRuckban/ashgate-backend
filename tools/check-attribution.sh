#!/bin/sh
# Usage: check-attribution.sh <what is checked> < text
# Fails when the text has a Co-Authored-By trailer or an AI attribution line (CLAUDE.md, "Rules").
if grep -Eiq -e '^[[:space:]]*co-authored-by[[:space:]]*:' -e 'generated with \[?claude'; then
  echo "error: $1 has a Co-Authored-By trailer or an AI attribution line. Remove it (CLAUDE.md, \"Rules\")." >&2
  exit 1
fi
exit 0
