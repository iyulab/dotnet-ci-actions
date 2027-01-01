# dotnet-ci-actions

Reusable GitHub composite Actions for .NET CI pipelines, and a program that writes the notices of a .NET container image.

## Actions

### `vulnerability-scan`

Fails the job if `dotnet list package --vulnerable` reports any vulnerable NuGet
package, direct or transitive. `dotnet list package --vulnerable` alone does not
fail the build on its own — it only prints a report — so this action greps that
report and turns a hit into a non-zero exit.

```yaml
- name: Restore dependencies
  run: dotnet restore

- name: Vulnerability scan
  uses: iyulab/dotnet-ci-actions/vulnerability-scan@<commit-sha>  # pin to a commit, not @main
```

With an explicit solution/project file:

```yaml
- name: Vulnerability scan
  uses: iyulab/dotnet-ci-actions/vulnerability-scan@<commit-sha>  # pin to a commit, not @main
  with:
    project: MySolution.slnx
```

**Requires**: dependencies already restored (`dotnet restore` run earlier in the
job) and `dotnet` on `PATH` (e.g. via `actions/setup-dotnet`).

**Pin to a commit SHA**, not `@main` — a branch ref is mutable, so referencing it
lets this repo change what a consumer's CI runs without that consumer reviewing
or approving the change. Update the pin when you intentionally want a newer
version of the action.

| Input | Required | Default | Description |
|---|---|---|---|
| `project` | no | `''` | Path to a solution or project file. Left empty, `dotnet` discovers the single solution/project in the current directory. |

### `internal-token-scan`

Fails the job if any published text in the checked-out tree names something
only an insider can look up. A published repository is read by people outside
the organisation that develops it, and text written for an internal reader does
not become internal again by sitting in a comment: a fix is written while its
ticket is on screen, the ticket's name goes into the comment explaining the fix,
and every review that reads the change for correctness slides straight past it.

The built-in patterns are deliberately narrow -- only tokens a machine can judge
without context:

| What | Rule | Pattern |
|---|---|---|
| internal ticket or backlog id | `ticket-id` | `\b(HD-\d+\|P\d+-[a-z]\b\|BD-\d{8}-\d+)` |
| internal cycle number | `cycle-number` | `\bcycle-\d+\b` |
| internal working document | `working-document` | `\bclaudedocs\b\|\bISSUE-[A-Za-z0-9][A-Za-z0-9-]*\.md\b` |
| absolute local path | `local-path` | `(?<![A-Za-z0-9])[A-Za-z]:(?:\\{1,2}+\|/(?!/))(?!Program Files(?: \(x86\))?[\\/]\|Windows[\\/])\|/home/[a-z]\|/Users/[A-Za-z]` |

A drive path is reported with either slash (`D:\lib`, `D:/lib`). The system roots every Windows runner has --
`Program Files`, `Program Files (x86)` and `Windows` -- are not reported, since they name no one's
workstation; `https://...`, `file:///...` and `key:/v` are not drive paths.

```yaml
- name: Checkout
  uses: actions/checkout@v7

- name: Internal token scan
  uses: iyulab/dotnet-ci-actions/internal-token-scan@<commit-sha>  # pin to a commit, not @main
```

Some files have to carry such a string: a test about drive paths is handed one, and a guard against a
token has to spell it. Allow exactly that -- one rule in one file -- instead of dropping a directory from
the scan, which stops reading everything else in it:

```yaml
- name: Internal token scan
  uses: iyulab/dotnet-ci-actions/internal-token-scan@<commit-sha>  # pin to a commit, not @main
  with:
    allow: |
      # path handling tests are handed drive paths
      local-path tests/Sample.Tests/PathTests.cs
```

Each entry is `<rule> <file>`. The file is relative to `path` and compared as written -- there are no
wildcards, and a file of the same name elsewhere is not covered. Every other rule still applies to an
allowed file. The log shows how many matches each entry let through, and an entry that lets none through
fails the scan, so a renamed file or a removed string does not leave an allowance behind. The rule of an
`extra-patterns` line is `extra-1`, `extra-2`, ... by its position among them.

The scan refuses to pass on an empty corpus: it must read more than `min-files`
files and must have read `must-contain`, or it fails as not covering the
repository. A scanner that resolved the wrong root would otherwise find nothing
and pass forever.

**Requires**: a checked-out tree and GNU `grep` (for `-P`); `ubuntu-latest`
runners have it. Needs no `dotnet` -- place it before `setup-dotnet` or in any
job that checks out the repository.

Runs from a shell too, for the same result the job would give:

```bash
SCAN_PATH=. bash path/to/dotnet-ci-actions/internal-token-scan/scan.sh
```

Its own checks live beside it -- `internal-token-scan/test.sh` runs the scan against the
fixtures under `internal-token-scan/fixtures/` (one tree that must fail, one that must pass, one that
passes only with its allowances) and this repository's CI runs them on every push.

| Input | Required | Default | Description |
|---|---|---|---|
| `path` | no | `.` | Directory to scan. |
| `extensions` | no | `cs,md,ts,py,csproj,props,slnx,yml,yaml,json,sh,ps1,toml,sql,graphql,xml,txt` | Comma-separated file extensions to read. |
| `include-names` | no | `Dockerfile` | Comma-separated exact file names to read as well (files with no extension). Ignore files (`.gitignore`, `.dockerignore`) are deliberately not read: naming a private directory there is how it stays private. |
| `exclude-dirs` | no | `.git,bin,obj,node_modules,dist,.venv,TestResults,coverage,claudedocs` | Comma-separated directory names pruned at any depth. |
| `extra-patterns` | no | `''` | Newline-separated extra PCRE patterns appended to the built-in set. |
| `allow` | no | `''` | Newline-separated `<rule> <file>` allowances (see above). An unknown rule stops the scan; an entry that exempts nothing fails it. |
| `min-files` | no | `20` | The scan must read more files than this. |
| `must-contain` | no | `README.md` | A file name that must be among the files read, compared as written (not as a pattern). |

### `package-consumer-check`

Packs the repository and looks at the result from where a package consumer
sits — two things no build of the repository itself can see:

- **What is in each package.** Every packaged `lib/<tfm>/<name>.dll` must carry
  `lib/<tfm>/<name>.xml` beside it (the API documentation an IDE shows; it is
  only packed when `GenerateDocumentationFile` is on), and every package must
  declare a readme it actually contains and a license.
- **Whether the README's code compiles for a reader.** A solution builds its
  README examples against nothing, and its own tests reference packages the
  reader was never told to add, so a quick start can stop compiling while every
  build stays green. Mark each complete-program snippet with a comment on the
  line before its fence — invisible on a rendered README:

  ````markdown
  <!-- snippet: compile packages="Acme.Core Acme.DependencyInjection Microsoft.Extensions.DependencyInjection" -->
  ```csharp
  var services = new ServiceCollection();
  ...
  ```
  ````

  Each marked snippet is compiled as `Program.cs` of a fresh console project
  referencing exactly the packages its marker names. Every one of them must
  also appear in a `dotnet add package` line of the same README — what compiles
  is what the reader was told to install. Packages this repository packs are
  referenced at the version just packed (a unique pre-release number, so the
  check runs before anything is published); any other package at the
  `--version` its install line gives, or the latest stable one when the line
  gives none. Unmarked fences (fragments) are not compiled.

```yaml
- name: Setup .NET
  uses: actions/setup-dotnet@v6
  with:
    dotnet-version: 10.0.x

- name: Package consumer check
  uses: iyulab/dotnet-ci-actions/package-consumer-check@<commit-sha>  # pin to a commit, not @main
  with:
    project: MySolution.slnx
    min-snippets: '1'
```

**Requires**: `dotnet` on `PATH`, `unzip`/`zipinfo` (present on `ubuntu-latest`)
and network access to nuget.org for packages the repository does not pack.

Runs from a shell too, for the same result the job would give:

```bash
CHECK_MIN_SNIPPETS=1 bash path/to/dotnet-ci-actions/package-consumer-check/check.sh
```

Its own checks live beside it — `package-consumer-check/test.sh` packs and
builds the fixtures under `package-consumer-check/fixtures/` (one library that
must pass, a solution whose library packs on build, one carrying every defect the
check reports), each from a copy without `bin/` and `obj/`, as a CI checkout has none.

| Input | Required | Default | Description |
|---|---|---|---|
| `project` | no | `''` | Solution or project file to pack. Left empty, `dotnet` finds the single one in the current directory. |
| `readme` | no | `README.md` | README whose marked snippets are compiled. |
| `require-xml-docs` | no | `true` | `'true'` fails any packaged assembly without its XML documentation. |
| `min-snippets` | no | `0` | Fewer marked snippets than this fails, so a marker lost in an edit does not turn the snippet check into a silent pass. |

### `nuget-unpublished`

Says whether a release still has something to publish: given the version the
packages were packed at, it asks nuget.org about **every** packed `.nupkg` and
outputs `any` — `true` when at least one is not there yet. Asking about every
package (not one sentinel) means a release that pushed some packages and then
failed is finished by the next run. It fails closed: an answer from nuget.org
other than the package's version list or "no such package" fails the step
rather than reading as "not published". A release workflow that runs on every
green CI uses it to stop when the version is already out.

```yaml
- name: Pack
  run: dotnet pack --no-build -c Release -o ./nupkgs /p:PackageVersion=${{ steps.version.outputs.version }}

- name: Find the packages nuget.org does not have yet
  id: unpublished
  uses: iyulab/dotnet-ci-actions/nuget-unpublished@<commit-sha>  # pin to a commit, not @main
  with:
    version: ${{ steps.version.outputs.version }}

- name: Push to NuGet.org
  if: steps.unpublished.outputs.any == 'true'
  run: dotnet nuget push ./nupkgs/*.nupkg --api-key ${{ secrets.NUGET_API_KEY }} --source https://api.nuget.org/v3/index.json --skip-duplicate
```

**Requires**: `curl` and `jq` on the runner (both on `ubuntu-latest`).

| Input | Required | Default | Description |
|---|---|---|---|
| `version` | yes | — | The version the packages were packed at. A `.nupkg` at another version fails the step. |
| `packages` | no | `./nupkgs` | Directory holding the packed `.nupkg` files (`.snupkg` are ignored). Empty fails the step. |

| Output | Description |
|---|---|
| `any` | `'true'` when at least one package is not on nuget.org at that version, else `'false'`. |

## For image builds

### `image-notices`

Not an action but a program for a stage of a Dockerfile. An image passes on more than the program in it: the
NuGet packages the program is published with, and the packages of the base image, some of them under the GPL or
LGPL. `image-notices` reads both from what was built, not from a list kept by hand, and writes:

| File | What it says |
|---|---|
| `THIRD-PARTY.md` | every NuGet package of the program: version, license, copyright |
| `texts/` | the license and notice files those packages carry |
| `BASE-IMAGE.md` | every Ubuntu package of the base image: version, the exact source package, whether its notice names the GPL or LGPL |
| `named/` | the texts of the licenses the two lists name |

```dockerfile
# syntax=docker/dockerfile:1
ARG DOTNET_RUNTIME=mcr.microsoft.com/dotnet/aspnet:11.0
FROM ${DOTNET_RUNTIME} AS base

FROM build AS notices          # the stage that restored the packages and published to /out
ARG DOTNET_RUNTIME
ADD https://github.com/iyulab/dotnet-ci-actions.git#<commit-sha>:image-notices /notices
COPY --from=base /var/lib/dpkg/status /base/status
COPY --from=base /usr/share/doc /base/doc
RUN dotnet run --file /notices/notices.cs Acme /out/Acme.Server.deps.json /licenses "$DOTNET_RUNTIME" /base
COPY LICENSE /licenses/

FROM base
COPY --from=notices /licenses /licenses
```

`--file` matters where the stage's working directory holds a project: without it, `dotnet run` runs that project.

The build stops at a package that names no license, at one under a license whose text is not in
`image-notices/licenses` (add it once the license fits), and at a base image in which no package names the GPL,
which means its notices were not read.

**Requires**: BuildKit, the .NET 10 SDK or later in the build stage, and an Ubuntu-based .NET image, unmodified.
