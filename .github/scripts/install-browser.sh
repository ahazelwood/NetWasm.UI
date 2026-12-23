#!/usr/bin/env bash
# Installs a Playwright browser: install-browser.sh <folder with playwright.ps1> <browser>
# WebKit also needs Ubuntu packages. Chromium and Firefox run on what the runner has: for them Playwright would only add
# fonts and media codecs.
# The package server sometimes slows to a crawl on one connection and is fast on the next. So the first try gets little
# time and later ones more. What a stopped try downloaded is kept, and a package it left half installed is finished first.
set -uo pipefail
deps=
[ "$2" = webkit ] && deps=--with-deps
for limit in ${INSTALL_LIMITS:-75 150 300}; do
  timeout --kill-after=10 "$limit" pwsh "$1/playwright.ps1" install $deps "$2" && exit 0
  echo "::warning::Installing $2 failed or took longer than $limit s."
  if [ -n "$deps" ]; then
    sudo pkill -x apt-get || true
    sudo dpkg --configure -a || true
  fi
done
exit 1
