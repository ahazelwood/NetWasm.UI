#!/usr/bin/env bash
# Installs a Playwright browser: install-browser.sh <folder with playwright.ps1> <browser>
# Firefox and WebKit also need Ubuntu packages. Chromium runs without: for it Playwright would only add fonts.
# A package download sometimes stalls for many minutes. So apt gives up on a silent server after 10 s and tries again,
# and each whole try has a time limit. What a stopped try downloaded is kept, and a package it left half installed is
# finished first.
set -uo pipefail
limit=${INSTALL_LIMIT:-150}
deps=--with-deps
if [ "$2" = chromium ]; then
  deps=
else
  echo 'Acquire::http::Timeout "10"; Acquire::https::Timeout "10";' | sudo tee /etc/apt/apt.conf.d/99-short-timeout > /dev/null
fi
for try in 1 2 3; do
  timeout --kill-after=10 "$limit" pwsh "$1/playwright.ps1" install $deps "$2" && exit 0
  echo "::warning::Installing $2: try $try failed or took longer than $limit s."
  if [ -n "$deps" ]; then
    sudo pkill -x apt-get || true
    sudo dpkg --configure -a || true
  fi
done
exit 1
