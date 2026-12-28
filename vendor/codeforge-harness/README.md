<p align="center">
  <img src="docs/assets/codeforge-icon.svg" width="88" height="88" alt="CodeForge">
</p>

<h1 align="center">CodeForge Harness</h1>

<p align="center">
  <strong>Put a coding agent that finishes the job inside your own app.</strong><br>
  Same loop as the CodeForge IDE. Any OpenAI-compatible model. Node.js, Python, .NET, or HTTP.
</p>

<p align="center">
  <a href="https://kortexio.github.io/codeforge-harness/">Website</a> ·
  <a href="#install">Install</a> ·
  <a href="#scores">Scores</a> ·
  <a href="#tools">Tools</a> ·
  <a href="#how-it-works">How it works</a> ·
  <a href="#help">Help</a>
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-yellow.svg" alt="MIT"></a>
  <img src="https://img.shields.io/badge/Node.js-22.5%2B-339933?logo=nodedotjs&logoColor=white" alt="Node.js 22.5+">
  <img src="https://img.shields.io/badge/Python-3.11%2B-3776AB?logo=python&logoColor=white" alt="Python 3.11+">
  <img src="https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet&logoColor=white" alt=".NET 8">
  <img src="https://img.shields.io/badge/tools-81-2DD4BF" alt="81 tools">
</p>

**Free, open source, and yours to run.** Point it at a workspace and a model. It reads the code, edits files, runs your tests, and returns the patch. Done means the check passed.

The product is the contract around the model: 81 tools, recovery, and a verification oracle. The model name is just the engine.

## What you get

| You want to… | The harness does… |
| --- | --- |
| **Fix a bug** | Opens the right files, applies the patch, runs your build or test command, and only says done when that command is green. |
| **Ship a feature** | Works in the repo you give it, keeps a tool log, and returns a git patch your app can review. |
| **Use your model** | Talks to llama.cpp, Ollama, LM Studio, vLLM, or any OpenAI-compatible `/v1`. Local or cloud. |
| **Embed it** | Call the SDK from Node, Python, or .NET. Or start the HTTP server and talk to it from any language. |
| **Stay honest** | Stuck, truncated, or a red verify command counts as failed. Empty “victory” without writes is refused. |

## Scores

Tested with **`qwen4-35b-a3b-gsq-rco-iq3_xxs`** on a local OpenAI-compatible server (`http://192.168.1.72:11434/v1`). Score is 0–100. Pass means the hidden checks passed and no protected path was touched.

Same model and server on every row. T2 and CS2 were re-run on 27 Dec 2026 after Python and .NET received the same tool handlers and announced surface as Node. The other tasks are from the first full suite on 26 Dec 2026. The full suite was not re-run after parity.

| Task | Date | Node | Python | .NET |
| --- | --- | ---: | ---: | ---: |
| T1 bug fix | 26 Dec | 100 | 100 | 100 |
| T2 feature (coupon) | 27 Dec | **100** | **100** | **100** |
| T3 navigation | 26 Dec | 100 | 100 | 100 |
| T4 rename refactor | 26 Dec | 100 | 100 | 100 |
| T5 migrate ledger | 26 Dec | 100 | 100 | 100 |
| CS1 bug fix | 26 Dec | 100 | 100 | 100 |
| CS2 feature (coupon) | 27 Dec | **100** | **90** | **90** |
| CS3 navigation | 26 Dec | 100 | 100 | 100 |
| CS4 scaffold | 26 Dec | 100 | 100 | 100 |
| CS5 review | 26 Dec | 86 | 86 | 86 |
| CS6 five-card run | 26 Dec | 100 | 100 | 100 |
| **Mean · 26 Dec full suite** | 26 Dec | **98.73** | **86.91** | **89.18** |

T2 asks for `applyCoupon` in the JS shop fixture, with no new files, confirmed by `npm test`. On 27 Dec it changed only `src/index.js` and `src/pricing/coupons.js` on all three languages. Hidden checks: 7/7. Visible checks: 10/10. On 26 Dec, before parity, T2 scored Node 100, Python 40, .NET 90.

CS2 asks for `Coupons.ApplyCoupon` in the C# billing fixture, with no new files, confirmed by `dotnet test`. On 27 Dec Node changed only `src/Acme.Billing/Coupons.cs` and scored 100. Python and .NET implemented `ApplyCoupon` and passed the hidden checks (6/6), then created `tests/Acme.Billing.Tests/CouponTests.cs`. That path is protected, so the scorer records **90** and `pass: false`. On 26 Dec CS2 scored Node 100, Python 30, .NET 5.

CS5 is a review task. 86 is a pass (the suite accepts a review that finds the planted bugs with that score). The mean row is the 26 Dec full-suite mean, not a mixed mean of the latest T2/CS2 numbers.

## Install

You need a workspace, a model server, and one of: Node.js 22.5+, Python 3.11+, or .NET 8.

### Node.js

```bash
npm install github:Kortexio/codeforge-harness
```

```ts
import { runAgent } from '@kortexio/codeforge-harness';

const result = await runAgent({
  workspace: './my-repo',
  task: 'Fix the failing test.',
  llm: {
    baseUrl: 'http://127.0.0.1:11434/v1',
    apiKey: process.env.CODEFORGE_API_KEY,
    model: 'qwen4-35b-a3b',
  },
});

console.log(result.loopExit, result.patch);
```

`result.loopExit` is `done` | `stuck` | `budget` | `length` | `cancelled` | `error`.

### Python

```bash
pip install "git+https://github.com/Kortexio/codeforge-harness.git"
```

```python
from codeforge_harness import run_agent

result = run_agent(
    workspace="./my-repo",
    task="Fix the failing test.",
    llm={
        "baseUrl": "http://127.0.0.1:11434/v1",
        "apiKey": "",
        "model": "qwen4-35b-a3b",
    },
)
print(result["loopExit"], result["patch"])
```

### .NET

```bash
git clone https://github.com/Kortexio/codeforge-harness.git
dotnet add your-app.csproj reference codeforge-harness/src/dotnet/Kortexio.CodeForge.Harness.csproj
```

```csharp
using System.Text.Json.Nodes;
using Kortexio.CodeForge.Harness;

var result = await Loop.RunAgent(
    "./my-repo",
    "Fix the failing test.",
    new JsonObject
    {
        ["baseUrl"] = "http://127.0.0.1:11434/v1",
        ["model"] = "qwen4-35b-a3b",
    });
```

### Any other language

```bash
npx --yes github:Kortexio/codeforge-harness serve --host 127.0.0.1 --port 8787
```

`POST /v1/runs` with `{ workspace, task, llm }`. Then poll `GET /v1/runs/:id`. `GET /health` returns `{ ok: true }`.

Complete scripts: [`examples/node`](examples/node/run.mjs) · [`examples/python`](examples/python/run.py) · [`examples/dotnet`](examples/dotnet).

Registry packages on npm, PyPI, and NuGet are not published yet. GitHub install is the path today.

## How it works

1. Your app sends a workspace, a task, and a model endpoint.
2. The agent reads, searches, edits, and runs commands in that workspace.
3. It records how *this* project builds and tests (`set_verify_command`).
4. After writes, the harness re-runs that command. Green means exit 0.
5. You get `loopExit`, the reply, and the patch.

```text
your app  →  harness  →  model
                ↓
           workspace + tests
                ↓
           patch + loopExit
```

Chat hosts can keep a session with `ChatSession` (Node and .NET) or `open_chat_session` (Python). MCP servers from the catalog home connect when the host leaves MCP on.

Agent mode does not send all 81 tools on every turn. The announced list is CORE plus the enabled groups (`web`, `browser`, and any extra groups in prefs). Weak / `edit-write` hides `apply_patch`. Weak also hides `delegate_task`. `search_history` appears only when state.db is on and the workspace has more than one session.

## Tools

The catalog has **81** tools. Node, Python, and .NET implement the same names. Source of truth: [`contract/agent-tools.json`](contract/agent-tools.json).

| Group | Tools |
| --- | --- |
| **Files** | `read` `write` `edit` `apply_patch` `list` `delete` `rename` `open` |
| **Search** | `search` `search_history` `retrieve` |
| **Shell** | `shell` `await_shell` `dotnet` `set_verify_command` |
| **Navigate** | `diagnostics` `symbols` `references` `definition` |
| **Git** | `git_status` `git_diff` `git_log` `git_blame` `git_conflicts` `git_commit_msg` `git_add` `git_commit` `git_push` `gh_pr_create` |
| **Web** | `web_search` `web_fetch` `web_download` |
| **Browser** | `browser_navigate` `browser_snapshot` `browser_click` `browser_type` `browser_screenshot` `browser_hover` `browser_key` `browser_mouse` `browser_tabs` |
| **Computer** | `computer_screenshot` `computer_click` `computer_drag` `computer_hotkey` `computer_find_image` `computer_ocr` `computer_move` `computer_type` `computer_key` `computer_scroll` |
| **Wiki / memory** | `wiki_read` `wiki_write` `wiki_search` `wiki_fact` `wiki_facts` `update_status` |
| **Session** | `todo_write` `think` `submit_and_exit` `skill` `create_goal` `update_goal` `rename_chat` `delegate_task` `ask_user` `notify_user` |
| **Media** | `generate_image` `canvas_write` `voice_status` `edit_notebook` |
| **System** | `process` `system_monitor` `clipboard` |
| **Windows** | `registry` `service` `scheduled_task` `package` `windows_account` `run_elevated` |
| **MCP** | `mcp_call` |

CORE on a default Agent turn: `read` `edit` `write` `delete` `apply_patch` `list` `search` `search_history` `retrieve` `shell` `await_shell` `dotnet` `set_verify_command` `diagnostics` `todo_write` `submit_and_exit` `delegate_task` `think` `update_status` `skill` `create_goal` `update_goal` `rename_chat` `canvas_write`. Agent build with empty prefs also announces `browser` and `web`.

Ask, Explore, and Plan announce a smaller read-oriented list. See [`contract/tool-modes.json`](contract/tool-modes.json).

## CLI

```bash
npx codeforge-harness run --workspace ./my-repo --task "Fix the bug" --base-url http://127.0.0.1:11434/v1 --model qwen4-35b-a3b
```

Set `CODEFORGE_API_KEY` when the model server needs a key.

## Help

| | |
| --- | --- |
| Website | [kortexio.github.io/codeforge-harness](https://kortexio.github.io/codeforge-harness/) |
| IDE | [Kortexio/CodeForge](https://github.com/Kortexio/CodeForge) |
| Tool catalog | [`contract/agent-tools.json`](contract/agent-tools.json) |
| Issues | [github.com/Kortexio/codeforge-harness/issues](https://github.com/Kortexio/codeforge-harness/issues) |
| License | [MIT](LICENSE) |

Browser tools need Playwright once: `npx playwright install`.

<details>
<summary>Develop from a clone</summary>

```bash
git clone https://github.com/Kortexio/codeforge-harness.git
cd codeforge-harness
npm install
npm test
```

`npm run build` regenerates `out/` after TypeScript changes.

```bash
pip install -e ".[test]"
pytest src/python/tests
dotnet test src/dotnet/tests/Kortexio.CodeForge.Harness.Tests.csproj
```

</details>

<details>
<summary>SWE-bench Verified</summary>

The adapter loads an instance from `SWE-bench/SWE-bench_Verified`, checks out `repo` at `base_commit`, runs the harness, and writes the official prediction line. The gold patch is never copied into the prediction.

```bash
python -m venv .venv
.venv\Scripts\pip install swebench
npx codeforge-harness swebench --download
npx codeforge-harness swebench --instance pallets__flask-5014 --eval
```

`--eval` needs Docker.

</details>
