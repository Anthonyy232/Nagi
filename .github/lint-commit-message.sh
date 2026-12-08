#!/bin/sh
# $1: a commit message file, or a PR title and body written as one.
subject=$(head -n 1 "$1")

if ! printf '%s\n' "$subject" | grep -Eq '^(feat|fix|refactor|perf|test|docs|style|build|ci|chore|merge)(\([a-z0-9-]+\))?: [^A-Z ].*[^.]$'; then
  echo "subject is not 'type(scope): lowercase summary' without a full stop: $subject"
  exit 1
fi

if [ "${#subject}" -gt 80 ]; then
  echo "subject is longer than 80 characters: $subject"
  exit 1
fi

if grep -Eiq '^co-authored-by:.*(claude|copilot|cursor|codex|chatgpt|gemini|anthropic)|^([^[:alnum:][:space:]+-]+ )?generated with.*(claude|copilot|cursor|codex|chatgpt|gemini)' "$1"; then
  echo "message carries AI attribution"
  exit 1
fi
