#!/usr/bin/env bash
# Installs a Playwright browser and the system packages it needs: install-browser.sh <folder with playwright.ps1> <browser>
# A download from the Ubuntu mirror sometimes stalls for many minutes, so each try has a time limit. What a stopped try
# downloaded is kept, and a package it left half installed is finished first.
set -uo pipefail
limit=${INSTALL_LIMIT:-150}
for try in 1 2 3; do
  timeout --kill-after=10 "$limit" pwsh "$1/playwright.ps1" install --with-deps "$2" && exit 0
  echo "::warning::Installing $2: try $try failed or took longer than $limit s."
  sudo pkill -x apt-get || true
  sudo dpkg --configure -a || true
done
exit 1
