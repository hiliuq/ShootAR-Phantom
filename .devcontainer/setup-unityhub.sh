#!/usr/bin/env bash
set -euo pipefail

sudo apt-get update
sudo apt-get install -y wget gpg xdg-utils libsecret-1-0 libgbm1 libasound2

# Install Unity Hub from official Unity apt repo
wget -qO - https://hub.unity3d.com/linux/keys/public | gpg --dearmor | sudo tee /usr/share/keyrings/Unity_Technologies_ApS.gpg > /dev/null
echo "deb [signed-by=/usr/share/keyrings/Unity_Technologies_ApS.gpg] https://hub.unity3d.com/linux/repos/deb stable main" | sudo tee /etc/apt/sources.list.d/unityhub.list > /dev/null
sudo apt-get update
sudo apt-get install -y unityhub

# Install Google Chrome (.deb) so Unity Hub OAuth sign-in opens a real browser (Ubuntu 22.04 snap browsers don't work in Docker)
wget -q https://dl.google.com/linux/direct/google-chrome-stable_current_amd64.deb -O /tmp/chrome.deb
sudo apt-get install -y /tmp/chrome.deb
rm -f /tmp/chrome.deb
sudo xdg-settings set default-web-browser google-chrome.desktop || true

echo "Setup complete! Open Desktop (port 6080) and run: unityhub --no-sandbox"
