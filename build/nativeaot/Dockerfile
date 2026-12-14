# .NET SDK 11.0.101
FROM mcr.microsoft.com/dotnet/sdk@sha256:6a14ece77c00a311b43289dd63ba7ae5aec70242374648fb9c32e629a1434f7d AS sdk

# Build against the oldest supported glibc baseline, not the hosted runner's libc.
# UBI 8.10
FROM registry.access.redhat.com/ubi8/ubi@sha256:73071333d0cd7c526b6d7d01f0c9b709fd4a96c47853b1c9071e0a11284bd1da AS glibc
RUN dnf install -y clang gcc-c++ git libicu openssl-libs zlib-devel && dnf clean all
COPY --from=sdk /usr/share/dotnet /usr/share/dotnet
ENV PATH=/usr/share/dotnet:$PATH DOTNET_ROOT=/usr/share/dotnet DOTNET_ROLL_FORWARD=Major \
    HOME=/tmp/gitversion-home DOTNET_CLI_HOME=/tmp/gitversion-home
USER 1000:1000

# .NET SDK 11.0.101 on Alpine 3.24
FROM mcr.microsoft.com/dotnet/sdk@sha256:92a0af16d2c12d44bcbac29e985153764654e7242a42f3627cb5e03aa0a71a73 AS musl
RUN apk add --no-cache build-base clang git icu-data-full zlib-dev
ENV DOTNET_ROLL_FORWARD=Major HOME=/tmp/gitversion-home DOTNET_CLI_HOME=/tmp/gitversion-home
USER 1000:1000
