# Releasing MtlxWasmSharp

Distribution form (mirrors UsdWasmSharp): **GitHub public repo for
sources + GitHub Releases for the module binary**. The `.wasm` is
never committed to git history (`.gitignore` excludes `out/` and
`out-full/`); each release attaches the brotli-compressed module
with its sha256, plus the NuGet package. The library itself never
downloads anything implicitly — fetching is an explicit step
(`scripts/fetch-module.sh`), and `Mx.Initialize()` auto-discovers
the module once it is in a standard location.

## Repository description and topics

If not already set on the GitHub repository:

- **Description:** MaterialX for C# / .NET, powered by WebAssembly — generated typed bindings for MaterialX 1.39.5, no Python required
- **Topics:** `csharp`, `dotnet`, `materialx`, `webassembly`, `wasmtime`, `shader`, `graphics`

## Version correspondence

| MtlxWasmSharp | MaterialX | Wasmtime (.NET) | Emscripten | .NET |
|---|---|---|---|---|
| 0.1.0 | 1.39.5 | 51.0.2 | 7.0.5 | 10.0 |

A new MaterialX version means a new minor version here,
regenerated bindings (`./generate.sh`), and an updated row above.

## Version stamp set

Version figures are recorded in more places than the version
table. This is the complete set: when a source of truth changes
(a version bump, a MaterialX/Wasmtime/Emscripten pin change),
**every** row below must be updated, and
`dotnet run scripts/check-version-stamps.cs` must pass (it enforces the
automatable subset).

Sources of truth:

- **Library version / Wasmtime pin** —
  `src/MtlxWasmSharp/MtlxWasmSharp.csproj` (`<Version>`, Wasmtime
  `PackageReference`)
- **MaterialX pin** — the `v1.39.5` tag the build fetches into
  `src-mtlx/` (locally: the checkout; in CI: the clone step)

| # | Location | Stamp |
|---|---|---|
| 1 | `src/MtlxWasmSharp/MtlxWasmSharp.csproj` | `<Version>`, Wasmtime pin (source of truth) |
| 2 | `scripts/fetch-module.sh` / `.ps1` | Default release version (`v<Version>`) |
| 3 | `docs/RELEASING.md` | Version correspondence table (all five columns) |
| 4 | `.github/workflows/ci.yml` / `release.yml` | `EMSDK_VERSION`, `MATERIALX_VERSION` env pins |
| 5 | `README.md` | MaterialX version in the intro and coverage text; the `fetch-module.sh` example version in "Installing" |

## Cutting a release

Releases are automated by `.github/workflows/release.yml`.
Publishing is one action: **push a version tag**. The workflow
then does the rest — no manual asset upload, no pasted notes.

One-time setup for the nuget.org push (Trusted Publishing):
on nuget.org, confirm the account and register a Trusted
Publisher policy for owner `apras`, repository
`MtlxWasmSharp`, workflow file `release.yml`. Without it, the
workflow's NuGet login step fails on a real release (the
GitHub Release itself is created before that step).

Before tagging:

1. Land every change for the release on `main`, with the full
   "Version stamp set" above updated (`<Version>` in the csproj
   must equal the tag being created, without the `v`), and
   `dotnet run scripts/check-version-stamps.cs` passing.
2. Review `.github/release-notes-template.md` **in full** against
   the current README and SUMMARY.md — every number, limit, and
   verification description in the template must match the release
   being prepared; fix any staleness before tagging. (This step
   exists because a sibling project's published notes once kept
   two stale lines after its template was fixed.)
3. Add the new version's section to `CHANGELOG.md` (Keep a
   Changelog categories), covering the same ground as the release
   notes, and move any `Unreleased` entries into it.
4. Make sure CI is green on `main` at that commit.

Then tag and push:

```
git tag -a vX.Y.Z -m "MtlxWasmSharp X.Y.Z"
git push origin vX.Y.Z
```

The workflow checks out the tag and:

1. Fails immediately if the tag disagrees with the csproj
   `<Version>`.
2. Builds both modules from source at the tag (`build.sh`,
   `build-full.sh`; same setup-emsdk provisioning and MaterialX
   prefix caching as CI, MaterialX cloned at the pinned tag).
3. Runs the full gate: `./run-tests.sh` (Python-wheel oracle,
   spike regression, the 26-check API suite, auto-discovery
   scenarios). All must PASS.
4. Compresses the full module with brotli quality 11 and
   generates the `.sha256` asset in the committed format
   (`<hash>  mtlx.wasm`).
5. Packs the NuGet package (`scripts/pack-nuget.sh`) from the
   same module.
6. Composes the release notes from
   `.github/release-notes-template.md`, filling in the version
   correspondence (from the csproj and the workflow's pinned
   versions) and the computed asset sizes and hashes. The run
   fails if any template placeholder is left unfilled.
7. Creates the GitHub Release with the three assets attached,
   using the workflow's built-in `GITHUB_TOKEN`
   (`contents: write`). If a Release for the tag already exists,
   the workflow fails instead of overwriting it.
8. Pushes the NuGet package to nuget.org via **Trusted
   Publishing** (OIDC): `NuGet/login` exchanges the job's
   id-token for a short-lived API key (for the nuget.org
   account `apras`), so no long-lived key is stored anywhere.
   This needs a Trusted Publisher policy on nuget.org for this
   repository and workflow file, registered beforehand (see
   the one-time setup note at the top of this section).

Notes on the automated flow:

- A rebuild is not guaranteed byte-identical to a module built
  elsewhere — that is expected. The notes and the `.sha256` asset
  always describe the module the workflow actually built and
  verified, and the fetch scripts verify downloads against those
  published `.sha256` assets — NOT against any hash recorded in
  the repo (there is none for the module).
- **Dry run**: Actions → Release → *Run workflow* takes a version
  tag and defaults to `dry_run = true`: everything above runs,
  but the assets and the composed notes are uploaded as a workflow
  artifact instead of creating a Release. Use it to validate the
  flow (or a future tag's notes) before a real release. The
  optional `ref` input (dry run only) builds that ref's tree
  instead of the tag's — with `ref` set, the tag does not need to
  exist yet, which is how the flow was proven before v0.1.0. A
  manual run with `dry_run = false` creates the Release for an
  existing tag; the `ref` override is refused then, so a real
  Release always builds exactly the tagged tree.
- After publishing, **smoke-test the fetch path** against the
  published release: `bash scripts/fetch-module.sh vX.Y.Z` in a
  clean clone, then `./run-tests.sh`.
- After the Release is published, **read the published release
  notes once** and report any staleness found; fix the template
  on `main` for the next release (and correct the published notes
  where possible).
- If a tag is ever deleted after a Release was created from it,
  the Release is left behind as a **draft** — delete that draft
  in the Web UI before re-running the workflow for the tag, or
  the create step will keep failing on the existing Release.
- NuGet packages are **immutable once published**: a version can
  never be re-pushed. Treat the first nuget.org push of a version
  as one-shot and deliberate.

### Manual fallback

If the workflow is unavailable, the same release can be cut by
hand:

1. **Build both modules** from a clean checkout: `./build.sh`
   and `./build-full.sh` (needs Emscripten 7.0.5 and a MaterialX
   v1.39.5 checkout in `src-mtlx/`; see README "Building").
2. **Verify**: create the oracle environment
   (`python3 -m venv oracle/venv && oracle/venv/bin/pip install
   "MaterialX==1.39.5"`), then `./run-tests.sh`. All checks must
   PASS.
3. **Compress** the module with brotli quality 11 and write its
   hash in the committed format:
   `brotli -q 11 -o mtlx.wasm.br out-full/mtlx.wasm` and
   `(cd out-full && sha256sum mtlx.wasm) > mtlx.wasm.sha256`.
4. **Pack** the NuGet package: `bash scripts/pack-nuget.sh`.
5. **Tag and create the GitHub Release** `vX.Y.Z` with the three
   assets (`mtlx.wasm.br`, `mtlx.wasm.sha256`,
   `MtlxWasmSharp.X.Y.Z.nupkg`). Compose the notes from
   `.github/release-notes-template.md`, filling in the
   placeholders by hand. Do not claim verification beyond what
   actually ran.

CI (`.github/workflows/ci.yml`) rebuilds both modules from source
and runs the full gate on Linux; the release workflow above
publishes Releases. No credentials live in this repo: the
workflow uses the repository's built-in `GITHUB_TOKEN`, and the
manual fallback uses the maintainer's own GitHub login.
