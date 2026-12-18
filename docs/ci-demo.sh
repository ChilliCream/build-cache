#!/usr/bin/env bash
# Exercise the published plugin with disposable checkouts and a persistent store.
# Requires Bash, Git, the .NET 11 SDK, and access to NuGet.
set -euo pipefail

root=$(mktemp -d)
trap 'rm -rf -- "$root"' EXIT
export CI=true
export ChilliCreamBuildCacheRoot="$root/store"
export ChilliCreamBuildCacheUserDirectory="$root/user"
export NUGET_PACKAGES="$root/packages"
src="$root/source"
mkdir -p "$src"/{App,Lib}
git init -q "$src"
cat > "$src/Directory.Build.props" <<'XML'
<Project>
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="ChilliCream.Build.Cache" Version="0.1.0" PrivateAssets="all" />
  </ItemGroup>
</Project>
XML
echo '-graph' > "$src/Directory.Build.rsp"
echo '<Project Sdk="Microsoft.NET.Sdk" />' > "$src/Lib/Lib.csproj"
echo 'public static class Greeting { public static string Text => "hello"; }' > "$src/Lib/Greeting.cs"
cat > "$src/App/App.csproj" <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
  <ItemGroup><ProjectReference Include="../Lib/Lib.csproj" /></ItemGroup>
</Project>
XML
echo 'System.Console.WriteLine(Greeting.Text);' > "$src/App/Program.cs"
git -C "$src" add .
git -C "$src" -c user.name=Demo -c user.email=demo@example.org commit --no-gpg-sign -qm "Initial sample"

build() (
    mode=$1
    path=$2
    expected=$3
    git clone -q "$src" "$root/$path"
    cd "$root/$path"
    echo "Building in $path with $mode"
    dotnet restore App/App.csproj
    dotnet build App/App.csproj -c Release --no-restore -v:n -tl:off \
        -p:ChilliCreamBuildCacheMode="$mode" > "$root/$mode-$path.log" || {
        cat "$root/$mode-$path.log"
        exit 1
    }
    grep 'ChilliCream.Build.Cache: .* hits (' "$root/$mode-$path.log"
    grep -q "ChilliCream.Build.Cache: $expected hits " "$root/$mode-$path.log"
    test "$(dotnet App/bin/Release/net11.0/App.dll)" = hello
)

build WriteOnly checkout 0
mv "$root/checkout" "$root/first-job"
build ReadOnly checkout 2
build ReadOnly another-path 0
mv "$root/checkout" "$root/second-job"
build Verify checkout 0
grep 'verify: 2 projects compared with their entries, 0 differ' "$root/Verify-checkout.log"
