# CI

`.github/workflows/ci.yml` contains no build logic. It calls two reusable workflows of
[ashokjung/github-actions-platform](https://github.com/ashokjung/github-actions-platform) at the tag `v1`.

```mermaid
flowchart LR
    push[Push or PR] --> build[dotnet-ci: build, format, tests, coverage 80%]
    push --> scan[security-scan: Gitleaks, Semgrep, Trivy, CodeQL, SBOM]
    build --> image[docker-build: build, Trivy image scan, push, SBOM, provenance]
    scan --> image
```

The image job runs only when all gates pass, and the image is scanned before it is pushed.

| Event | Image tags on Docker Hub |
|---|---|
| Push to `main` | `main`, `latest`, `sha-<commit>` |
| Tag `v1.2.3` | `1.2.3`, `1.2`, `sha-<commit>` |
| Pull request from this repository | `pr-<number>`, `sha-<commit>` |
| Pull request from a fork or Dependabot | Not pushed, only built and scanned |

## Setup

1. Add the repository secrets `DOCKERHUB_USERNAME` and `DOCKERHUB_TOKEN` (Read & Write token). Without them, a push to
   `main` fails on purpose.
2. After the first green run, protect `main` and require the CI checks.

The image name is `<DOCKERHUB_USERNAME>/<repository name>`. To change it, set `image-name` in the `image` job. To use
GitHub's registry instead, set `registry: ghcr` and remove the `secrets` block.

## Settings we chose, and why

| Setting | Reason |
|---|---|
| `coverage-threshold: 80` | The baseline from the project brief |
| Integration tests run in the main pass, not with `run-integration-tests` | The platform collects coverage only in the main pass |
| No `treat-warnings-as-errors` | A new NuGet security advisory would break unrelated work. Trivy blocks on real ones |
| `linux/amd64` only | The SDK is slow and unreliable under QEMU emulation. For arm64, use a native runner |
| `trivy.yaml` in the root | The chart refuses to render without an image. Without these values Trivy would skip it silently |

## Run the checks before you push

```bash
dotnet build ClaimsProcessing.slnx -c Release
dotnet format ClaimsProcessing.slnx --verify-no-changes
dotnet test ClaimsProcessing.slnx --collect "XPlat Code Coverage"
trivy fs --scanners vuln,misconfig --severity CRITICAL,HIGH .
```

## If CI fails

| Message | Fix |
|---|---|
| `Run 'dotnet format' locally` | Do that and commit |
| Coverage below 80% | Add tests, or check the assembly split in [testing.md](testing.md) |
| `registry credentials are missing` | Add the two Docker Hub secrets |
| Trivy blocks the image | Update the package or rebuild on a newer base image. For a justified exception, add the CVE to `.trivyignore` with a reason and an expiry date |
| Reusable workflow not found | The platform repository must be public, or shared with this one in its Actions settings |
