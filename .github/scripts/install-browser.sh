#!/usr/bin/env bash
# Installs a Playwright browser: install-browser.sh <folder with playwright.ps1> <browser>
# WebKit also needs Ubuntu packages. Chromium and Firefox run on what the runner has: for them Playwright would only add
# fonts and media codecs.
# The package server sometimes slows to a crawl on one connection and is fast on the next. So the first try gets little
# time and later ones more. What a stopped try downloaded is kept, and a package it left half installed is finished first.
# With DEB_CACHE set to a folder, WebKit's packages are taken from it and, after an install, saved to it. apt checks them
# against its index and downloads only what is missing or has a newer version, so an old folder does no harm.
set -uo pipefail
archives=/var/cache/apt/archives
deps=
[ "$2" = webkit ] && deps=--with-deps
if [ -n "$deps" ] && compgen -G "${DEB_CACHE:-}/*.deb" > /dev/null; then
  sudo cp "$DEB_CACHE"/*.deb "$archives/" || true
fi

# Without the versions the server no longer has, so the folder doesn't grow.
save_packages() {
  [ -n "$deps" ] && [ -n "${DEB_CACHE:-}" ] && compgen -G "$archives/*.deb" > /dev/null || return 0
  sudo apt-get -qq autoclean || true
  mkdir -p "$DEB_CACHE" && cp "$archives"/*.deb "$DEB_CACHE/" || true
}

for limit in ${INSTALL_LIMITS:-75 150 300}; do
  timeout --kill-after=10 "$limit" pwsh "$1/playwright.ps1" install $deps "$2" && save_packages && exit 0
  echo "::warning::Installing $2 failed or took longer than $limit s."
  if [ -n "$deps" ]; then
    sudo pkill -x apt-get || true
    sudo dpkg --configure -a || true
  fi
done
exit 1
