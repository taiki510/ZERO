# 実行用イメージは構想どおり Debian 13（trixie）を土台にする。
# .NET 10 の公式イメージには Debian 版がないため、公式の ASP.NET Core 実行環境イメージ（Ubuntu 版）から
# dotnet 本体だけを取り出して載せる（docs/adr/0001-technology-stack.md）。
# すべての土台イメージはダイジェストで固定し、更新は Dependabot の PR で行う。
# 固定は scripts/check-image-pins.sh が確かめる（FROM、COPY の --from、RUN の --mount の from=）。
# syntax の指示（先頭の「# syntax=…」）は、ビルドの前に別のイメージ（Dockerfile の読み取り部品）を取ってくるので
# 使わない。BuildKit に組み込みの読み取り部品で足りる（#95）。検査は syntax・escape の指示、ヒアドキュメント、
# ONBUILD、コメントの外の ASCII 以外の文字を落とす（BuildKit と読み方が分かれうるため。一覧は検査の冒頭）。

FROM node:26-trixie-slim@sha256:0266f6c9d930c7e62881a56f737231ea23fc02b0e96703da0784a09032f71389 AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json web/.npmrc ./
# 外から部品を取る RUN（npm ci・dotnet restore）は、ビルドの秘密 zero_build_ca（証明書の束）があるときだけ、それを信頼する（#785）。
# 渡すのはクラウドのセッションの scripts/dev-app.sh だけ（deploy/compose.cloud.yaml）。TLS を中継するプロキシの認証局を信頼させるため。
# 秘密は RUN の間だけ /run/secrets/ に見え、イメージの層・履歴に残らない。環境変数も、その RUN のシェルの中でだけ付ける（ENV にしない）。
# 渡さないとき（仮想マシン・CI・オーナーの端末）は、マウントも環境変数もなく、今までと同じ証明書で取る（required=false）。
# npm（Node）には NODE_EXTRA_CA_CERTS、dotnet（Linux では OpenSSL の読み方）には SSL_CERT_FILE で渡す。どちらも足す形で効く
# （OpenSSL は SSL_CERT_FILE のほかに既定の証明書のフォルダも読む。#785 で、読めない束を渡しても restore が通ることを確かめた）。
# 束は scripts/dev-app.sh が OS の証明書の束も含めて作るので、仮に置き換わっても公開の認証局は信頼したまま。
RUN --mount=type=secret,id=zero_build_ca,required=false \
    if [ -s /run/secrets/zero_build_ca ]; then export NODE_EXTRA_CA_CERTS=/run/secrets/zero_build_ca; fi \
    && npm ci
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:8e275ae10c1e25bad09a33afd15ae38a96fb8c7b7183b3a158a35d58e4dd46da AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN --mount=type=secret,id=zero_build_ca,required=false \
    if [ -s /run/secrets/zero_build_ca ]; then export SSL_CERT_FILE=/run/secrets/zero_build_ca; fi \
    && dotnet restore src/Zero.Api/Zero.Api.csproj --locked-mode
RUN dotnet publish src/Zero.Api/Zero.Api.csproj -c Release -o /app --no-restore
COPY --from=web /src/web/dist /app/wwwroot

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble@sha256:e4f02c02f087efd118ac2d279306df7ef2c686945dd9e42e53a5666564830cd7 AS dotnet-runtime

FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates libicu76 libssl3t64 tzdata \
    && rm -rf /var/lib/apt/lists/*
COPY --from=dotnet-runtime /usr/share/dotnet /usr/share/dotnet
RUN ln -s /usr/share/dotnet/dotnet /usr/bin/dotnet \
    && groupadd --system --gid 1654 app \
    && useradd --system --uid 1654 --gid app --no-create-home --shell /usr/sbin/nologin app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_RUNNING_IN_CONTAINER=true
WORKDIR /app
COPY --from=build /app ./
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Zero.Api.dll"]
