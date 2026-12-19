# SPDX-License-Identifier: AGPL-3.0-or-later
#
# silexgis-pipeline-lint: checks a repository's silexgis.pipeline.yaml as a SilexGIS build would,
# for a club's own CI. Not part of an installation: nothing here is started by docker compose.
#
# Built from the server directory, so the checker is compiled from the same sources as the
# application's own validation:
#   docker build -f deploy/pipeline-lint/Dockerfile -t silexgis-pipeline-lint server
# and run over the working directory, read-only and without a network:
#   docker run --rm --network none -v "$PWD:/work:ro" silexgis-pipeline-lint --format github
#
# The image holds the program, the two assemblies it references and what they bring (the domain's
# geometry library and orientation statistics module, the JSON Schema and YAML packages), and the
# .NET runtime - nothing else. Only the three projects and the build files they read are copied into
# the build, so nothing of the application or its configuration can reach the published folder;
# scripts/pipeline-lint-check.mjs compares that folder with its allow-list.
FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props ./
COPY src/SilexGis.Domain/ src/SilexGis.Domain/
COPY src/SilexGis.Pipelines.Files/ src/SilexGis.Pipelines.Files/
COPY src/SilexGis.PipelineLint/ src/SilexGis.PipelineLint/
# The domain's one module of the survey library: orientation statistics, which reference nothing but
# the base class library. The library's own build settings come with it; the rest of the submodule
# does not.
COPY external/Directory.Packages.props external/
COPY external/ThIDE/Directory.Build.props external/ThIDE/
COPY external/ThIDE/src/Directory.Build.props external/ThIDE/src/
COPY external/ThIDE/src/Therion.Orientation/ external/ThIDE/src/Therion.Orientation/
RUN dotnet publish src/SilexGis.PipelineLint -c Release -o /out -p:DebugType=none -p:GenerateDocumentationFile=false

FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine AS runtime
COPY --from=build /out/ /app/
WORKDIR /work
# The runtime image's own unprivileged account.
USER app
ENTRYPOINT ["dotnet", "/app/silexgis-pipeline-lint.dll"]
