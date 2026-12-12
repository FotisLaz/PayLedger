#!/usr/bin/env bash
# Fails when an image that is running has an older .NET runtime than the given one. A base image can lag behind a
# security release, and only the image that runs can prove it doesn't.
#
# Usage: RESOURCE_GROUP=payledger check-runtime.sh 10.0.16
#    or: IMAGES="<image> <image>" check-runtime.sh 10.0.16     to check images without asking Azure.
set -euo pipefail

minimum="${1:?usage: check-runtime.sh <minimum version>}"
images="${IMAGES:-}"
if [ -z "$images" ]; then
  for app in payledger-api payledger-web payledger-fakeprovider; do
    images="$images $(az containerapp show --resource-group "${RESOURCE_GROUP:?Set RESOURCE_GROUP}" --name "$app" \
      --query 'properties.template.containers[0].image' --output tsv | tr -d '\r')"
  done
fi

failed=0
for image in $images; do
  runtimes=$(docker run --rm --entrypoint dotnet "$image" --list-runtimes)
  for name in Microsoft.NETCore.App Microsoft.AspNetCore.App; do
    version=$(sed -nE "s/^$name ([0-9.]+) .*/\1/p" <<< "$runtimes" | sort -V | tail -n 1)
    if [ -n "$version" ] && [ "$(printf '%s\n' "$minimum" "$version" | sort -V | head -n 1)" = "$minimum" ]; then
      echo "OK   $image has $name $version"
    else
      echo "FAIL $image has $name ${version:-missing}, older than $minimum"
      failed=1
    fi
  done
done
exit "$failed"
