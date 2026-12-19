#!/usr/bin/env bash
set -euo pipefail

image=${1:?Expected a locally available DonBot API image}
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
curl -fsSL --retry 3 --max-time 120 \
    https://github.com/baaron4/GW2-Elite-Insights-Parser/releases/download/v3.34.0.0/GW2EICLI.zip \
    -o "$work/cli.zip"
echo "14a54d5630c5f8f6714c9097276afba88ab84cca6cbc461e5764f5204342110c  $work/cli.zip" | sha256sum --check
unzip -q "$work/cli.zip" -d "$work/cli"

run=(docker run --rm --pull=never --network=none
    --mount "type=bind,source=$work/cli,target=/opt/ei,readonly")
dll=/opt/ei/GuildWars2EliteInsights-CLI.dll
# The CLI prints its version before settings migration, so also require a successful exit.
"${run[@]}" --entrypoint dotnet "$image" "$dll" -h > "$work/help"
grep -Fw '3.34.0.0' "$work/help"

sample=${2:-$(find DonBot.Tests/Fixtures -type f \( -iname '*.zevtc' -o -iname '*.evtc' \) -print -quit)}
if [[ -z "$sample" ]]; then
    echo 'No offline combat log fixture available. Skipping parse.'
    exit 0
fi
cat > "$work/offline.conf" <<'EOF'
OutLocation=/out
SaveAtOut=false
SaveOutJSON=true
SaveOutHTML=false
CompressRaw=false
UploadToDPSReports=false
UploadToWingman=false
UploadToRaidar=false
SendEmbedToWebhook=false
SendSimpleMessageToWebhook=false
AutoDiscordBatch=false
EOF
input="/sample.${sample##*.}"
"${run[@]}" --mount "type=bind,source=$(realpath "$sample"),target=$input,readonly" \
    --mount "type=bind,source=$work/offline.conf,target=/offline.conf,readonly" \
    --tmpfs /out:rw,size=1g,mode=1777 --entrypoint /bin/sh "$image" \
    -ec 'timeout 300 dotnet "$1" -c /offline.conf "$2" >/dev/null 2>&1 && test -s /out/*.json' sh "$dll" "$input"
