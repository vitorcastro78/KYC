namespace Kortexio.CodeForge.Harness;

public static class ToolContract
{
    public static string Build(IEnumerable<string>? activeNames, bool weak)
    {
        var active = activeNames?.ToHashSet(StringComparer.Ordinal);
        bool Has(params string[] names) => active is null || names.Any(active.Contains);
        var strong = !weak;
        var lines = new List<string>
        {
            "### Tool contract",
            "Call tools to inspect and change the workspace. Chat text alone never updates files.",
        };
        var mutations = new List<string>();
        if (Has("edit")) mutations.Add(strong ? "edit (block/function spans)" : "edit (surgical)");
        if (Has("write")) mutations.Add("write (create/full replace)");
        if (Has("apply_patch")) mutations.Add("apply_patch (when exposed)");
        if (mutations.Count > 0) lines.Add($"Mutations: {string.Join(", ", mutations)}.");
        if (Has("edit") || Has("apply_patch"))
        {
            lines.Add(strong
                ? "Before edit/apply_patch: read the target this turn; copy a unique contiguous span (prefer a whole function or block) without line-number prefixes. Prefer apply_patch when exposed for multi-hunk or multi-file changes."
                : "Before edit/apply_patch: read the target span this turn; copy old_string from that result (omit \"  N|\" prefixes). Never invent old_string from memory.");
        }
        if (Has("edit") || Has("write") || Has("apply_patch"))
        {
            lines.Add("If a mutate tool reports already applied / identical / nothing to change — stop retrying that change and continue elsewhere or summarize.");
        }
        if ((Has("edit") && Has("write")) || Has("apply_patch"))
        {
            lines.Add(strong
                ? "When a step needs several independent changes (new files, or non-overlapping spans), issue all those edit/write/apply_patch calls in the same response. Prefer one apply_patch with multiple hunks when that tool is exposed."
                : "When a step needs several independent changes (new files, or edits to different spans of one file), issue all those edit/write calls in the same response. They run in the order given and each reports its own result; do not wait for a reply between them.");
        }
        var explore = new List<string>();
        if (Has("retrieve")) explore.Add("retrieve");
        if (Has("diagnostics")) explore.Add("diagnostics");
        if (Has("symbols") || Has("definition") || Has("references")) explore.Add("symbols/definition/references");
        if (Has("read")) explore.Add("read");
        if (Has("search")) explore.Add("search");
        if (Has("list")) explore.Add("list");
        if (explore.Count > 0) lines.Add($"Exploration: {string.Join(", ", explore)}.");
        if (Has("retrieve") && Has("read"))
        {
            lines.Add(strong
                ? "Locate code with retrieve (or a known symbol), then read each path once. A file that fits comes back whole; do not page it. Batch independent reads of different paths in one step. Use search only with a concrete pattern already present in a tool result."
                : "Locate code with one retrieve on the symptom (or a known symbol), then read that path once, then mutate. Use search only with a concrete pattern already present in a tool result; do not walk the repo with serial greps.");
            lines.Add("Issue independent retrieve/read calls together when useful.");
        }
        var commands = new List<string>();
        if (Has("shell")) commands.Add("shell (cmd.exe)");
        if (Has("dotnet")) commands.Add("dotnet");
        if (Has("web_search") || Has("web_fetch")) commands.Add("web_search/web_fetch for docs the repo does not contain");
        if (Has("await_shell")) commands.Add("await_shell for background jobs");
        if (commands.Count > 0) lines.Add($"Commands: {string.Join("; ", commands)}.");
        if (Has("browser_navigate", "browser_snapshot", "browser_click", "browser_type"))
        {
            lines.Add("Browser: Playwright bundled with CodeForge (one Chromium for any workspace). browser_key sends Enter, Space, WASD and arrows. browser_mouse clicks viewport pixels. Use those for a canvas or WebGL game; browser_click and browser_type only hit HTML. Canvas pixels are in browser_screenshot, not in the text snapshot. Do not tell the user to open the URL. Do not add Playwright to the workspace. mcp_call is not the page driver. Use computer_* only for the OS desktop.");
        }
        if (Has("computer_click", "computer_screenshot"))
        {
            lines.Add("Computer: virtual-screen pixels across monitors. It bypasses the shell sandbox and needs a grant for this turn. Screenshot and OCR are allowed during an approval dialog; input is not.");
        }
        if (Has("computer_ocr"))
        {
            lines.Add("To act on visible text, call computer_ocr with find, then click the returned cx,cy. Do not guess pixel positions from memory.");
        }
        if (Has("computer_find_image"))
        {
            lines.Add("To click a picture rather than text, call computer_find_image with a template image, then computer_click at the returned cx,cy. A score below the minimum is no match — do not click a guess.");
        }
        if (Has("process", "system_monitor", "registry", "service", "scheduled_task", "package", "windows_account"))
        {
            lines.Add("Windows: prefer process / system_monitor / registry / service / scheduled_task / package / windows_account over shell equivalents (tasklist, reg, sc, schtasks, winget, net user). Read actions run directly; changes show an approval dialog and report the state read back afterwards. An \"Error:\" result means the change did not take effect.");
        }
        if (Has("run_elevated"))
        {
            lines.Add("Access denied means the action needs Administrator: use run_elevated (the user confirms at the UAC prompt) — do not retry the same call.");
        }
        if (Has("ask_user"))
        {
            lines.Add("When a decision belongs to the user (destructive choice, ambiguous target, missing credential), call ask_user with options instead of guessing. A dismissed question is not consent.");
        }
        lines.Add("Prefer dedicated tools over shell for file and git operations.");
        if (Has("think")) lines.Add("Call `think` before a non-obvious next action; it has no side effects.");
        if (Has("update_status")) lines.Add("Prefer update_status before a final wrap-up.");
        if (Has("submit_and_exit"))
        {
            lines.Add("When open work is finished and verified, call submit_and_exit (summary + verified). Prose alone does not end an Agent turn with writes, open plan items, or open checklist rows.");
        }
        var effectful = new List<string>();
        if (Has("edit")) effectful.Add("edit");
        if (Has("write")) effectful.Add("write");
        if (Has("shell")) effectful.Add("shell");
        if (Has("browser_click", "browser_type", "browser_navigate")) effectful.Add("browser act");
        var effectPhrase = effectful.Count > 0 ? string.Join("/", effectful) : "an effectful tool";
        lines.Add($"Implementation finish: exploration-only (read/search/list/…) is not done. After a short look, call {effectPhrase} or reply `blocked: <reason>`. A bug list or plan is not a substitute for applying the change.");
        lines.Add(Has("browser_navigate")
            ? "Runnable UI/apps: build/test green is not done — call browser_navigate and browser_screenshot before the final summary. CodeForge bundles Playwright for every workspace. A canvas, WebGL or 2D canvas frame is in that screenshot; the text snapshot only names the canvas and will look unchanged. Do not ask the user to open the URL. Do not reply blocked because the snapshot has no game pixels. Do not add Playwright to the workspace."
            : "Runnable UI/apps: build/test green is not done — launch the app (shell start/dev) and observe the process output before the final summary. Opening a window that still fails at runtime is not done.");
        if (Has("search") && (Has("edit") || Has("write") || Has("apply_patch")))
        {
            lines.Add("Renaming or removing an identifier is done only when a search for the old name in the requested scope returns no hits — definitions, imports, call sites and object/export keys (`oldName: x.newName` still exposes oldName). Passing tests do not prove a rename. Keep the old name only if the task asks for an alias.");
        }
        lines.Add("Final reply: short summary of what tools changed (or that nothing was needed) — not an unapplied patch pasted as the answer.");
        return string.Join("\n", lines);
    }
}
