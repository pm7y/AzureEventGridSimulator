# start with an sdk enabled alpine image so we can build source
# Base images are pinned by digest so a build always gets the image that was reviewed;
# Dependabot (docker ecosystem) raises a PR when a newer digest is published for the tag.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0-alpine@sha256:044eb0d119adb0b9f8a2a9ad039742d61aa70ff17a8e9d67648464250da0193e AS build
WORKDIR /source

# copy build configuration files first
COPY /src/Directory.Build.props .
COPY /src/Directory.Packages.props .
COPY /src/.editorconfig .

# copy source
COPY /src/AzureEventGridSimulator ./AzureEventGridSimulator

ARG TARGETARCH
RUN rid="linux-musl-arm64" \
    && if [ "$TARGETARCH" = "amd64" ]; then rid="linux-musl-x64"; fi \
    && echo $rid > /tmp/rid

# build source and publish as single file called 'AzureEventGridSimulator'
# Note: CI=true skips the CSharpier and git-hook targets in Directory.Build.props, because the
#       tool manifest and .git aren't in the build context (the release zips and the tool also build with CI=true)
# Note: Trimming is disabled because the custom mediator (assembly scanning), Asp.Versioning, configuration binding and System.Text.Json rely on reflection
RUN dotnet publish ./AzureEventGridSimulator/AzureEventGridSimulator.csproj \
    -c release -o /artifact \
    -r "$(cat /tmp/rid)" \
    -v q \
    --nologo \
    --self-contained true \
    -p:PublishReadyToRun=false \
    -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:PublishSingleFile=true \
    -p:PublishTrimmed=false \
    -p:CI=true

# add binary artifact to new runtime-deps only image
FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine@sha256:f6805049ef0969622875474e9f7e6c0e9110c04a03de9d7e76d1fbd907b4324f
WORKDIR /app

# apply Alpine's security fixes, so the image doesn't wait for Microsoft to rebuild the base image
# (container scanning finds these; Dependabot only updates the pinned digest), then add tzdata
# incase we want to set the timezone
# hadolint ignore=DL3018
RUN apk upgrade --no-cache \
    && apk add --no-cache tzdata

ENV ASPNETCORE_URLS=

# copy the binary only
COPY --from=build /artifact/AzureEventGridSimulator .

# run as the base image's non-root 'app' user (UID 1654, the .NET images' APP_UID), which owns
# /app and the default /app/dead-letters folder; bind mounts keep their host ownership and permissions.
# The UID is numeric so hosts and Kubernetes' runAsNonRoot can check it without resolving a name.
# Only the two folders are chowned: a recursive chown would copy the ~100 MB binary into another
# layer. The binary stays root-owned (0755), so the app user can run it but not write to it.
RUN mkdir -p /app/dead-letters && chown 1654 /app /app/dead-letters
USER 1654

ENTRYPOINT ["./AzureEventGridSimulator"]
