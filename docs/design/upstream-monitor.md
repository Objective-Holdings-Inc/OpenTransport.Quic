# Upstream monitor (step 3)

A scheduled GitHub Actions workflow in this repository that checks the upstream items we depend
on, compares them with a stored state file, and reports what changed as a comment on one
tracking issue **in this repository**. It never writes to any other repository: the job uses the
workflow's own `GITHUB_TOKEN`, which can read public repositories but has write scopes only on
this one, so posting elsewhere is impossible rather than merely avoided. `DESIGN-LOCK.md` D5's
guard is the workflow's existence (`.github/workflows/upstream-monitor.yml`), delivered in slice
M1.

## 1. Watched items

`.github/upstream-monitor/watch.json` (data, reviewed like code):

```json
{
  "schemaVersion": 1,
  "items": [
    { "id": "github:dotnet/runtime#53533", "kind": "issue", "repo": "dotnet/runtime", "number": 53533, "why": "QUIC datagram API (milestone 12.0.0)" },
    { "id": "github:dotnet/runtime#123418", "kind": "issue", "repo": "dotnet/runtime", "number": 123418, "why": "closed duplicate proposal; watch for reopen" },
    { "id": "github:dotnet/runtime#130375", "kind": "pull", "repo": "dotnet/runtime", "number": 130375, "why": "msquic loading on macOS" },
    { "id": "github:dotnet/runtime#114912", "kind": "issue", "repo": "dotnet/runtime", "number": 114912, "why": "QUIC tests disabled on macOS" },
    { "id": "github:dotnet/runtime#137461", "kind": "issue", "repo": "dotnet/runtime", "number": 137461, "why": "OpenSSL 4 libmsquic" },
    { "id": "github:microsoft/msquic#6490", "kind": "issue", "repo": "microsoft/msquic", "number": 6490, "why": "OpenSSL 4 support in msquic" },
    { "id": "github:dotnet/aspnetcore#42784", "kind": "issue", "repo": "dotnet/aspnetcore", "number": 42784, "why": "WebTransport datagrams" },
    { "id": "github:dotnet/aspnetcore#42788", "kind": "issue", "repo": "dotnet/aspnetcore", "number": 42788, "why": "WebTransport follow-ups" },
    { "id": "github:dotnet/aspnetcore#65406", "kind": "issue", "repo": "dotnet/aspnetcore", "number": 65406, "why": "QUIC + datagrams" },
    { "id": "github:dotnet/aspnetcore#70384", "kind": "issue", "repo": "dotnet/aspnetcore", "number": 70384, "why": "H3_DATAGRAM codepoint" },
    { "id": "github:dotnet/aspnetcore#70386", "kind": "issue", "repo": "dotnet/aspnetcore", "number": 70386, "why": "uni stream reader completed at FIN" },
    { "id": "github:dotnet/aspnetcore#70395", "kind": "issue", "repo": "dotnet/aspnetcore", "number": 70395, "why": "finished streams never released" },
    { "id": "github:dotnet/aspnetcore#70396", "kind": "issue", "repo": "dotnet/aspnetcore", "number": 70396, "why": "reset of unidentified stream faults connection" },
    { "id": "file:dotnet/runtime@main:src/libraries/System.Net.Quic/ref/System.Net.Quic.cs", "kind": "file", "repo": "dotnet/runtime", "ref": "main", "path": "src/libraries/System.Net.Quic/ref/System.Net.Quic.cs", "why": "any public API change, including datagrams landing" },
    { "id": "release:microsoft/msquic", "kind": "release", "repo": "microsoft/msquic", "why": "new msquic version to pin" },
    { "id": "ietf:draft-ietf-webtrans-http3", "kind": "ietf-draft", "name": "draft-ietf-webtrans-http3", "why": "WebTransport over HTTP/3" },
    { "id": "ietf:draft-ietf-webtrans-overview", "kind": "ietf-draft", "name": "draft-ietf-webtrans-overview", "why": "WebTransport overview" }
  ]
}
```

## 2. State file

Stored as `state.json` at the root of the orphan branch `automation/upstream-monitor` (not on
`main`, so state commits never trigger CI or releases). One entry per watched `id`; the fields
compared are exactly the ones listed per kind. Values below are the baseline seen on 2026-11-30
[verified: `gh api` and the datatracker API on that date].

```json
{
  "schemaVersion": 1,
  "checkedAt": "2026-11-30T19:30:00Z",
  "items": {
    "github:dotnet/runtime#53533": {
      "kind": "issue",
      "title": "QUIC Datagram API",
      "state": "open",
      "stateReason": null,
      "locked": false,
      "milestone": "12.0.0",
      "labels": ["api-suggestion", "area-System.Net.Quic"],
      "assignees": [],
      "comments": 52,
      "lastCommentUrl": "https://github.com/dotnet/runtime/issues/53533#issuecomment-7064312081",
      "updatedAt": "2026-11-21T14:43:21Z"
    },
    "github:dotnet/runtime#130375": {
      "kind": "pull",
      "title": "fix msquic loading on macOS",
      "state": "open",
      "draft": true,
      "merged": false,
      "headSha": "bad5a4d1aee3f59cacc75952526b64e656ac414f",
      "comments": 6,
      "reviewState": null,
      "updatedAt": "2026-10-14T17:10:44Z"
    },
    "file:dotnet/runtime@main:src/libraries/System.Net.Quic/ref/System.Net.Quic.cs": {
      "kind": "file",
      "blobSha": "d8dbf635bef66d6304eaa6cec7e2ef5e459a69a5"
    },
    "release:microsoft/msquic": {
      "kind": "release",
      "latestTag": "v2.6.4",
      "publishedAt": "2026-11-10"
    },
    "ietf:draft-ietf-webtrans-http3": {
      "kind": "ietf-draft",
      "rev": "17",
      "time": "2026-11-02T23:19:10Z",
      "expires": "2027-05-06T23:19:10Z",
      "states": ["active", "wg-lc", "idexists"],
      "stdLevel": null
    }
  }
}
```

Entries not shown follow the same per-kind shapes; the first run records them.

Fields per kind:

| Kind | Source | Compared fields |
| --- | --- | --- |
| `issue` | `GET /repos/{repo}/issues/{n}` plus the last item of `/comments` | `title`, `state`, `stateReason`, `locked`, `milestone`, `labels`, `assignees`, `comments`, `lastCommentUrl` |
| `pull` | `GET /repos/{repo}/pulls/{n}` plus latest review | the issue fields plus `draft`, `merged`, `headSha`, `reviewState` |
| `file` | `GET /repos/{repo}/contents/{path}?ref={ref}` | `blobSha` (the report links the file history) |
| `release` | `GET /repos/{repo}/releases/latest` | `latestTag`, `publishedAt` |
| `ietf-draft` | `GET https://datatracker.ietf.org/api/v1/doc/document/{name}/?format=json`, state URIs resolved to slugs through `/api/v1/doc/state/{id}/` | `rev`, `time`, `expires`, `states`, `stdLevel` |

`updatedAt` is stored for the report's context but never by itself counts as a change (GitHub
bumps it for reactions and bot edits).

## 3. Behaviour

1. Load `watch.json` and the previous `state.json` (empty on the first run).
2. Fetch every item. Any fetch or parse error fails the job, posts nothing and keeps the old
   state: an error is never reported as "no change".
3. Diff field by field. Items in `watch.json` but not in state are "new baseline"; items in state
   but no longer watched are dropped silently from the new state.
4. No differences: write nothing, post nothing, exit 0.
5. Differences: write `report.md` and set `changed=true`. The report lists each changed item with
   a link, `field: old -> new` lines, and the number of new comments with a link to the newest.
   A `file` item links to the file's commit history on `{ref}` (a blob SHA is not a commit, so
   there is no compare view).
6. The workflow comments on the open issue labelled `upstream-monitor` (creating the label and the
   issue on first use), then commits the new state. If the comment fails, the state is not saved,
   so the next run reports again (at least once delivery).

The comparison runs in a C# single-file script, `Scripts/UpstreamMonitor.cs`, like
`Scripts/BannedTerms.cs`. It uses `HttpClient` with the `GH_TOKEN` header for GitHub and no
credentials for the datatracker, and `System.Text.Json` with a source-generated context (no
reflection-based serialisation, matching the AOT rule). About 20 requests per run, far below the
`GITHUB_TOKEN` rate limit.

## 4. Workflow

`.github/workflows/upstream-monitor.yml`:

```yaml
name: upstream-monitor
on:
  schedule:
    - cron: "17 6 * * 1" # Mondays 06:17 UTC
  workflow_dispatch:
permissions:
  contents: write # push the state branch of this repository only
  issues: write # comment on this repository's tracking issue only
concurrency:
  group: upstream-monitor
  cancel-in-progress: false
jobs:
  monitor:
    runs-on: ubuntu-latest
    timeout-minutes: 10
    env:
      GH_TOKEN: ${{ github.token }}
      STATE_BRANCH: automation/upstream-monitor
    steps:
      - uses: actions/checkout@v4
        with:
          fetch-depth: 1
      - uses: actions/setup-dotnet@v4
        with:
          global-json-file: global.json

      - name: Load previous state
        run: |
          if git ls-remote --exit-code --heads origin "$STATE_BRANCH" > /dev/null; then
            git fetch --depth 1 origin "$STATE_BRANCH"
            git show FETCH_HEAD:state.json > "$RUNNER_TEMP/state.json"
            echo "HAS_STATE_BRANCH=true" >> "$GITHUB_ENV"
          else
            echo '{"schemaVersion":1,"items":{}}' > "$RUNNER_TEMP/state.json"
            echo "HAS_STATE_BRANCH=false" >> "$GITHUB_ENV"
          fi

      - name: Compare with upstream
        id: compare
        run: >
          dotnet Scripts/UpstreamMonitor.cs
          --watch .github/upstream-monitor/watch.json
          --state "$RUNNER_TEMP/state.json"
          --out-state "$RUNNER_TEMP/state.new.json"
          --report "$RUNNER_TEMP/report.md"
          --github-output "$GITHUB_OUTPUT"

      - name: Comment on the tracking issue
        if: steps.compare.outputs.changed == 'true'
        run: |
          gh label create upstream-monitor --color 5319e7 \
            --description "Weekly upstream change report" --force
          number="$(gh issue list --label upstream-monitor --state open \
            --json number --jq '.[0].number')"
          if [ -z "$number" ]; then
            number="$(gh issue create --title "Upstream monitor" --label upstream-monitor \
              --body "Weekly report of changes in the upstream items listed in .github/upstream-monitor/watch.json." \
              | sed 's#.*/##')"
          fi
          gh issue comment "$number" --body-file "$RUNNER_TEMP/report.md"

      - name: Save state
        if: steps.compare.outputs.changed == 'true'
        run: |
          git config user.name "upstream-monitor"
          git config user.email "noreply@git.objective.holdings"
          dir="$RUNNER_TEMP/state-branch"
          if [ "$HAS_STATE_BRANCH" = "true" ]; then
            git worktree add --detach "$dir" FETCH_HEAD
          else
            git worktree add --orphan -b "$STATE_BRANCH" "$dir"
          fi
          cp "$RUNNER_TEMP/state.new.json" "$dir/state.json"
          git -C "$dir" add state.json
          git -C "$dir" commit -m "chore(monitor): state $(date -u +%Y-%m-%d)"
          git -C "$dir" push origin "HEAD:refs/heads/$STATE_BRANCH"
```

Notes:

- The commit identity is the repository's required `noreply@git.objective.holdings` address, so the
  commit-email check in CI would accept it (it does not run on this branch anyway).
- Action references follow `ci.yml` (major tags). Pinning both workflows to commit SHAs is
  recommended in one change for the whole repository.
- `git worktree add --orphan` needs git 2.42 or later, which current `ubuntu-latest` images
  have [unverified: check the image's git version in M1].
- Adding an item is a `watch.json` change; the next run records its baseline and reports it as
  new, once.

## 5. Report example

```markdown
## Upstream changes, 2026-12-07

- dotnet/runtime#53533 QUIC Datagram API
  - comments: 52 -> 54 (newest: https://github.com/dotnet/runtime/issues/53533#issuecomment-...)
  - labels: [api-suggestion, area-System.Net.Quic] -> [api-ready-for-review, area-System.Net.Quic]
- draft-ietf-webtrans-http3
  - rev: 17 -> 18
  - states: [active, wg-lc, idexists] -> [active, wg-doc, idexists]
```

What happens next is a human decision: a label change to `api-ready-for-review` on #53533 or a
`blobSha` change of `ref/System.Net.Quic.cs` starts the migration review in
[datagram-api.md](datagram-api.md) § 7.
