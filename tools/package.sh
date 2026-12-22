#!/bin/sh
# Build a distributable zip of the mod: the folder a player unzips into GameData/.
#
# Flight logs are deliberately left out. They are this machine's test record,
# they are the bulk of the folder, and a fresh install should start with none.
set -eu

root=$(cd "$(dirname "$0")/.." && pwd)
stamp=$(date +%Y%m%d)
out="$root/dist"
staging=$(mktemp -d)
trap 'rm -rf "$staging"' EXIT

if [ ! -f "$root/GameData/BoosterLandingComputer/Plugins/BoosterLandingComputer.dll" ]; then
    echo "No built assembly. Run msbuild on the project first." >&2
    exit 1
fi

mkdir -p "$out"
cp -R "$root/GameData/BoosterLandingComputer" "$staging/BoosterLandingComputer"
rm -rf "$staging/BoosterLandingComputer/FlightLogs"
cp "$root/README.md" "$staging/BoosterLandingComputer/README.md"

zip_path="$out/BoosterLandingComputer-$stamp.zip"
rm -f "$zip_path"
(cd "$staging" && zip -q -r "$zip_path" BoosterLandingComputer)

echo "$zip_path"
unzip -l "$zip_path" | tail -n +2 | head -20
