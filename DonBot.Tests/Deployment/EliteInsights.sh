#!/usr/bin/env bash
set -euo pipefail

image=${1:?Expected a locally available DonBot API image}
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
curl -fsSL --retry 3 --max-time 120 \
    https://github.com/baaron4/GW2-Elite-Insights-Parser/releases/download/v3.34.1.0/GW2EICLI.zip \
    -o "$work/cli.zip"
echo "c906a09a157160b82ed9eb0ab9f314ce8a8fe8fa63adcc84604ef7db30c62b71  $work/cli.zip" | sha256sum --check
unzip -q "$work/cli.zip" -d "$work/cli"

run=(docker run --rm --pull=never --network=none
    --mount "type=bind,source=$work/cli,target=/opt/ei,readonly")
dll=/opt/ei/GuildWars2EliteInsights-CLI.dll
"${run[@]}" --entrypoint /bin/sh "$image" -ec '
    test "$(id -u)" = 1654
    test "$HOME" = /home/app
    for dir in "$HOME/.config" "$HOME/.local/share" /app/Logs /tmp/donbot; do
        test -d "$dir" && test -w "$dir" && test -x "$dir" || {
            echo "Missing or inaccessible directory: $dir" >&2
            exit 1
        }
    done
'

# Each invocation needs a fresh home. EI can print its version before crashing.
for flag in -h -v; do
    "${run[@]}" --entrypoint dotnet "$image" "$dll" "$flag" > "$work/output"
    grep -Ew 'v?3\.34\.1\.0' "$work/output"
done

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
