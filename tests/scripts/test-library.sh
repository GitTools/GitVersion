#!/usr/bin/env bash
# Run from the repository root with the collected NuGet directory as the argument.
set -euo pipefail

feed=${1:?Expected the directory containing the GitVersion packages}
shopt -s nullglob
packages=("$feed"/GitVersion.Lib.*.nupkg)
if (( ${#packages[@]} != 1 )); then
    echo "Expected exactly one GitVersion.Lib package in $feed" >&2
    exit 1
fi
version=${packages[0]##*/GitVersion.Lib.}
version=${version%.nupkg}

# Isolate both project references and cached packages from previous builds.
scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT
mkdir "$scratch/feed"
cp "$feed"/GitVersion.{Lib,Core}."$version".nupkg "$scratch/feed/"
cp tests/library/{Consumer.csproj,Program.cs,NuGet.Config} "$scratch/"
export NUGET_PACKAGES="$scratch/packages"
export DOTNET_ROLL_FORWARD=LatestPatch
dotnet build "$scratch/Consumer.csproj" --configuration Release \
    -p:GitVersionLibVersion="$version" -p:RestoreConfigFile="$scratch/NuGet.Config"

sha=$(git rev-parse HEAD)
for framework in net10.0 net11.0; do
    dotnet "$scratch/bin/Release/$framework/Consumer.dll" "$PWD" "$sha"
done
