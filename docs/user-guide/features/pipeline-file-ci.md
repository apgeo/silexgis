# Checking a pipeline file in your own CI

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/pipeline-file-ci.md)

[← Feature reference](README.md) · Related:
[The pipeline file of a linked repository](pipeline-file.md) · [Pipeline templates](pipeline-templates.md)

---

A mistake in `silexgis.pipeline.yaml` fails a build only after SilexGIS has fetched the commit. A club that
runs checks of its own on every push — GitHub Actions, GitLab CI, Forgejo Actions — can find the same mistake
before it is merged, with **`silexgis-pipeline-lint`**: a small command-line program built from SilexGIS's own
sources, which says of the file exactly what a build would say, with the same lines, columns and sentences.

It reads the file and nothing else. It runs nothing of the repository — no git, no Therion — and needs no
network and no account on any installation.

---

## Getting it

The checker comes as a container image. Until a ready image is published, a job builds it from the public
SilexGIS repository in two lines (the build fetches two packages and takes a minute or two):

```sh
git clone --depth 1 --recurse-submodules --shallow-submodules https://github.com/apgeo/silexgis.git silexgis-src
docker build -f silexgis-src/deploy/pipeline-lint/Dockerfile -t silexgis-pipeline-lint silexgis-src/server
```

and runs it over the repository, read-only and without a network:

```sh
docker run --rm --network none -v "$PWD:/work:ro" silexgis-pipeline-lint
```

Pin the clone to a released tag (`git clone --branch <tag> …`) to check with the rules of the version your
installation runs.

## What it says

```
silexgis-pipeline-lint [--format text|json|github] [--templates <folder>] [--strict] [<file>...]
silexgis-pipeline-lint --print-schema therion-1.json|pipeline-template-1.json
silexgis-pipeline-lint --version
```

- With no file named, it checks `silexgis.pipeline.yaml` in the working directory.
- `--format text` (the default) prints `file:line:column: code: sentence`, one line per problem, and
  `file: ok` for a file with nothing to say. `--format github` prints the lines GitHub and Forgejo show as
  notes on the commit, at the right line. `--format json` prints one result per file, for scripts.
- **Exit code** 0: nothing wrong; 1: at least one problem; 2: the program was used wrongly, or a file could
  not be read.
- `--print-schema` writes the file's schema (or the template schema) exactly as an installation serves it — a
  copy for an editor that checks YAML as you type.

What it checks is everything SilexGIS checks when it reads the file: the YAML it accepts, every key, the
template and its inputs, ids, paths and outputs — see [When the file is refused](pipeline-file.md#when-the-file-is-refused).
What it cannot check is whether the project compiles: that is found when the build runs.

### Your installation's templates

The checker knows SilexGIS's shipped templates. A file that extends one of **your installation's** templates
(`local/…`) is checked against it only if the checker is given it: download the template from the *Pipeline
templates* page (**Download**), commit the `.json` file to a folder of the repository — say `.silexgis/` — and
add `--templates .silexgis`. Without it, the checker warns `lint.template_not_given` and leaves the inputs
unchecked.

### `--strict`

`--strict` makes a `local/…` template that was not given a failure rather than a warning, and adds one check
of its own: that the Therion configuration the file names is in the repository (`lint.thconfig_missing`, the
path taken relative to the file's folder). That check is a convenience of the checker; an installation finds a
missing configuration when the build compiles.

---

## Three ready jobs

Each job builds the checker and checks the file on every push and pull request. Copy one into the repository.

### GitHub Actions — `.github/workflows/silexgis-pipeline.yml`

```yaml
name: SilexGIS pipeline file
on: [push, pull_request]
jobs:
  check:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - name: Build the checker
        run: |
          git clone --depth 1 --recurse-submodules --shallow-submodules https://github.com/apgeo/silexgis.git "$RUNNER_TEMP/silexgis-src"
          docker build -f "$RUNNER_TEMP/silexgis-src/deploy/pipeline-lint/Dockerfile" -t silexgis-pipeline-lint "$RUNNER_TEMP/silexgis-src/server"
      - name: Check silexgis.pipeline.yaml
        run: docker run --rm --network none -v "$PWD:/work:ro" silexgis-pipeline-lint --format github
```

### GitLab CI — `.gitlab-ci.yml`

```yaml
silexgis-pipeline:
  image: docker:27
  services: [docker:27-dind]
  variables:
    DOCKER_TLS_CERTDIR: "/certs"
  script:
    - apk add --no-cache git
    - git clone --depth 1 --recurse-submodules --shallow-submodules https://github.com/apgeo/silexgis.git /silexgis-src
    - docker build -f /silexgis-src/deploy/pipeline-lint/Dockerfile -t silexgis-pipeline-lint /silexgis-src/server
    - docker run --rm --network none -v "$CI_PROJECT_DIR:/work:ro" silexgis-pipeline-lint
```

The runner must allow Docker-in-Docker (a privileged runner, as GitLab.com's shared runners are). GitLab shows
the text lines in the job's log.

### Forgejo Actions — `.forgejo/workflows/silexgis-pipeline.yml`

```yaml
name: SilexGIS pipeline file
on: [push, pull_request]
jobs:
  check:
    runs-on: docker
    steps:
      - uses: https://code.forgejo.org/actions/checkout@v4
      - name: Build the checker
        run: |
          git clone --depth 1 --recurse-submodules --shallow-submodules https://github.com/apgeo/silexgis.git /tmp/silexgis-src
          docker build -f /tmp/silexgis-src/deploy/pipeline-lint/Dockerfile -t silexgis-pipeline-lint /tmp/silexgis-src/server
      - name: Check silexgis.pipeline.yaml
        run: docker run --rm --network none -v "$PWD:/work:ro" silexgis-pipeline-lint --format github
```

The runner's label (`docker` here) and whether its jobs may start containers are your Forgejo runner's
settings; Codeberg's hosted runners, for one, need the label they give.

Add `--templates .silexgis` to the last line of any of them when the file extends one of your installation's
templates, and `--strict` to fail on what would otherwise be a warning.

---

[← Feature reference](README.md) · [The pipeline file](pipeline-file.md)
