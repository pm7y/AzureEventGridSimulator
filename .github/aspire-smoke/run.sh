#!/usr/bin/env bash
# Runs AzureEventGridSimulator.Aspire.Hosting in a real AppHost.
#
# Usage: run.sh <target framework> <package version> <folder containing the package>
#
# Needs a container runtime, a trusted developer certificate, and a simulator image tagged with the
# package version. The project is generated outside the repo, so it gets the package the way a user
# does, without the repo's MSBuild settings.
set -euo pipefail

framework=$1
package_version=$2
feed=$(cd "$3" && pwd)

here=$(cd "$(dirname "$0")" && pwd)
versions="$here/../../src/Directory.Packages.props"

# .NET 8 and 9 get the Aspire version the package is built against, the last to support them.
# Newer frameworks get the Aspire version the repo's own AppHost uses.
case $framework in
    net8.0 | net9.0) aspire_package=Aspire.Hosting ;;
    *) aspire_package=Aspire.Hosting.AppHost ;;
esac
aspire_version=$(sed -n "s/.*Include=\"$aspire_package\" Version=\"\([^\"]*\)\".*/\1/p" "$versions")
echo "$framework: package $package_version, Aspire ${aspire_version:?not found in $versions}"

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cp "$here/Program.cs" "$work"

cat > "$work/AppHost.csproj" <<XML
<Project Sdk="Aspire.AppHost.Sdk/$aspire_version">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>$framework</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="AzureEventGridSimulator.Aspire.Hosting" Version="$package_version" />
  </ItemGroup>
</Project>
XML

cat > "$work/nuget.config" <<XML
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="smoke" value="$feed" />
  </packageSources>
</configuration>
XML

cd "$work"
dotnet build --output out

# What an AppHost's launchSettings.json would set
export ASPNETCORE_URLS=http://localhost:18888
export DOTNET_DASHBOARD_OTLP_ENDPOINT_URL=http://localhost:18889
export DOTNET_RESOURCE_SERVICE_ENDPOINT_URL=http://localhost:18890
export ASPIRE_ALLOW_UNSECURED_TRANSPORT=true
dotnet out/AppHost.dll
