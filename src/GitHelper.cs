namespace Revue;

public static class GitHelper
{
    public static string RunGit(string[] args, string cwd)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = System.Diagnostics.Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException(stderr.Trim());
        return stdout;
    }

    public static byte[] RunGitBytes(string[] args, string cwd)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = System.Diagnostics.Process.Start(psi)!;
        var stderrTask = proc.StandardError.ReadToEndAsync();
        using var ms = new MemoryStream();
        proc.StandardOutput.BaseStream.CopyTo(ms);
        proc.WaitForExit();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException(stderrTask.Result.Trim());
        return ms.ToArray();
    }

    // Git's built-in userdiff drivers know how to find the enclosing function
    // for the "@@ ... @@ <context>" hunk line, but they only activate through
    // gitattributes. Most repos never set them, leaving the default heuristic
    // (first unindented line), which for indented C#/Java/etc. reports the
    // class or namespace instead of the method.
    private const string FuncnameAttributes = """
        *.cs diff=csharp
        *.c diff=cpp
        *.h diff=cpp
        *.cc diff=cpp
        *.cpp diff=cpp
        *.cxx diff=cpp
        *.hh diff=cpp
        *.hpp diff=cpp
        *.hxx diff=cpp
        *.go diff=golang
        *.java diff=java
        *.kt diff=kotlin
        *.kts diff=kotlin
        *.py diff=python
        *.rb diff=ruby
        *.rs diff=rust
        *.php diff=php
        *.pl diff=perl
        *.pm diff=perl
        *.sh diff=bash
        *.bash diff=bash
        *.css diff=css
        *.html diff=html
        *.htm diff=html
        *.md diff=markdown
        *.markdown diff=markdown
        *.ex diff=elixir
        *.exs diff=elixir
        *.pas diff=pascal
        *.tex diff=tex
        *.f90 diff=fortran
        *.js diff=revue-js
        *.jsx diff=revue-js
        *.mjs diff=revue-js
        *.cjs diff=revue-js
        *.ts diff=revue-js
        *.tsx diff=revue-js
        *.mts diff=revue-js
        *.cts diff=revue-js
        """;

    // Git has no built-in JavaScript/TypeScript driver. Lines starting with "!"
    // are negative patterns that keep control-flow blocks from being reported
    // as the enclosing function.
    private const string JsFuncname =
        "!^[ \t]*(if|else|for|while|switch|catch|do|try|finally|return|with)([ \t(;{]|$)\n" +
        "^[ \t]*((export[ \t]+)?(default[ \t]+)?(declare[ \t]+)?(abstract[ \t]+)?(async[ \t]+)?(function\\*?|class|interface|enum|namespace|module)[ \t]+[A-Za-z_$].*)$\n" +
        "^[ \t]*((export[ \t]+)?(const|let|var)[ \t]+[A-Za-z_$][A-Za-z0-9_$]*[ \t]*(:[^=]*)?=[ \t]*(async[ \t]+)?(function|\\(|[A-Za-z_$][A-Za-z0-9_$]*[ \t]*=>).*)$\n" +
        "^[ \t]*(((public|private|protected|static|async|get|set|readonly|override|abstract)[ \t]+)*\\*?[A-Za-z_$#][A-Za-z0-9_$]*[ \t]*(<[^>]*>)?\\(.*\\)[ \t]*(:.*)?\\{[ \t]*)$";

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string[]> s_diffConfigArgs = new();

    /// <summary>
    /// Builds a "git diff" argument list that reports the enclosing function in
    /// each hunk header. Repo .gitattributes still take precedence because
    /// core.attributesFile is the lowest-priority attributes source; the user's
    /// own global attributes are carried over so overriding the setting loses
    /// nothing.
    /// </summary>
    public static List<string> DiffArgs(string repoRoot, params string[] args)
    {
        var config = s_diffConfigArgs.GetOrAdd(repoRoot, BuildDiffConfigArgs);
        return [.. config, "diff", .. args];
    }

    private static string[] BuildDiffConfigArgs(string repoRoot)
    {
        try
        {
            string? userFile = null;
            try { userFile = RunGit(["config", "--path", "--get", "core.attributesFile"], repoRoot).Trim(); }
            catch { /* unset */ }
            if (string.IsNullOrEmpty(userFile))
            {
                var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                userFile = Path.Combine(string.IsNullOrEmpty(xdg) ? Path.Combine(home, ".config") : xdg, "git", "attributes");
            }

            // Later lines win within one attributes file, so the user's rules go last.
            var content = FuncnameAttributes.Replace("\r\n", "\n") + "\n";
            if (File.Exists(userFile)) content += File.ReadAllText(userFile);

            var dir = Path.Combine(Path.GetTempPath(), "revue");
            Directory.CreateDirectory(dir);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)))[..16];
            var path = Path.Combine(dir, $"attributes-{hash}");
            if (!File.Exists(path)) File.WriteAllText(path, content);

            return ["-c", $"core.attributesFile={path.Replace('\\', '/')}", "-c", $"diff.revue-js.xfuncname={JsFuncname}"];
        }
        catch
        {
            return [];
        }
    }

    /// <summary>
    /// Resolves the commit a side of the base/head comparison reads from, or
    /// null for the working tree. Mirrors /api/diff: the old side is the merge
    /// base, the new side is head (the working tree when head is HEAD).
    /// </summary>
    public static string? ResolveSideRef(string side, string @base, string head, string repoRoot)
    {
        if (side == "old") return GetMergeBase(@base, head, repoRoot);
        return head == "HEAD" ? null : head;
    }

    /// <summary>
    /// Reads a file as it exists on one side of the comparison. Returns null
    /// when the file doesn't exist there (added on the new side, deleted on the
    /// old) or when the path escapes the repository.
    /// </summary>
    public static byte[]? ReadFileAtSide(string file, string side, string @base, string head, string repoRoot)
    {
        var normalized = file.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Split('/').Contains("..")) return null;

        var rev = ResolveSideRef(side, @base, head, repoRoot);
        if (rev is null)
        {
            var root = Path.GetFullPath(repoRoot);
            var full = Path.GetFullPath(Path.Combine(root, normalized));
            if (!full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return null;
            return File.Exists(full) ? File.ReadAllBytes(full) : null;
        }

        try { return RunGitBytes(["show", $"{rev}:{normalized}"], repoRoot); }
        catch { return null; }
    }

    /// <summary>
    /// Returns the current branch name, or null if HEAD is detached (or git fails).
    /// </summary>
    public static string? GetCurrentBranch(string repoRoot)
    {
        try
        {
            var name = RunGit(["rev-parse", "--abbrev-ref", "HEAD"], repoRoot).Trim();
            // Detached HEAD reports literal "HEAD" — treat as no branch
            if (string.IsNullOrEmpty(name) || name == "HEAD") return null;
            return name;
        }
        catch { return null; }
    }

    public static string ResolveDefaultBase(string repoRoot)
    {
        foreach (var r in new[] { "upstream/main", "origin/main", "main" })
        {
            try { RunGit(["rev-parse", "--verify", r], repoRoot); return r; }
            catch { }
        }
        return "HEAD~1";
    }

    public static List<DiffFile> ParseDiff(string rawDiff)
    {
        var result = new List<DiffFile>();
        if (string.IsNullOrWhiteSpace(rawDiff)) return result;

        var lines = rawDiff.Split('\n');
        string? currentFile = null;
        var patchLines = new List<string>();
        int additions = 0, deletions = 0;

        void Flush()
        {
            if (currentFile == null) return;
            result.Add(new DiffFile(currentFile, string.Join('\n', patchLines), additions, deletions));
            currentFile = null; patchLines.Clear(); additions = 0; deletions = 0;
        }

        foreach (var line in lines)
        {
            if (line.StartsWith("diff --git "))
            {
                Flush();
                var parts = line.Split(' ');
                var bPart = parts.Length >= 4 ? parts[3] : parts[^1];
                currentFile = bPart.StartsWith("b/") ? bPart[2..] : bPart;
                patchLines.Add(line);
            }
            else if (currentFile != null)
            {
                patchLines.Add(line);
                if (line.StartsWith("+") && !line.StartsWith("+++")) additions++;
                else if (line.StartsWith("-") && !line.StartsWith("---")) deletions++;
            }
        }
        Flush();
        return result;
    }

    public static bool HasWorkingTreeChanges(string repoRoot)
    {
        var output = RunGit(["status", "--porcelain"], repoRoot);
        return !string.IsNullOrWhiteSpace(output);
    }

    public static string GetMergeBase(string a, string b, string repoRoot)
    {
        return RunGit(["merge-base", a, b], repoRoot).Trim();
    }

    /// <summary>
    /// True when <paramref name="reference"/> resolves to the same commit as the
    /// current HEAD. Lets callers treat a head as "the current checkout"
    /// regardless of spelling -- the literal "HEAD", the checked-out branch
    /// name, or HEAD's own SHA -- instead of matching the string "HEAD".
    /// Returns false if either ref fails to resolve.
    /// </summary>
    public static bool ResolvesToHead(string reference, string repoRoot)
    {
        try
        {
            var target = RunGit(["rev-parse", "--verify", $"{reference}^{{commit}}"], repoRoot).Trim();
            var head = RunGit(["rev-parse", "--verify", "HEAD^{commit}"], repoRoot).Trim();
            return target.Length > 0 && string.Equals(target, head, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    /// <summary>
    /// For a tracking ref like "upstream/main", checks if the local ref is behind
    /// the remote by comparing local rev to `git ls-remote`. Returns the remote
    /// name and branch, plus how many commits behind, or null if up-to-date/not a remote ref.
    /// </summary>
    public static RefStatus? CheckRefStatus(string @ref, string repoRoot)
    {
        // Only check remote-tracking refs (e.g. "upstream/main", "origin/develop")
        var slash = @ref.IndexOf('/');
        if (slash <= 0) return null;

        var remote = @ref[..slash];
        var branch = @ref[(slash + 1)..];

        // Verify it's actually a remote
        try { RunGit(["remote", "get-url", remote], repoRoot); }
        catch { return null; }

        string localSha;
        try { localSha = RunGit(["rev-parse", @ref], repoRoot).Trim(); }
        catch { return null; }

        string remoteSha;
        try
        {
            var lsRemote = RunGit(["ls-remote", remote, $"refs/heads/{branch}"], repoRoot).Trim();
            if (string.IsNullOrEmpty(lsRemote)) return null;
            remoteSha = lsRemote.Split('\t')[0];
        }
        catch { return null; }

        if (localSha == remoteSha)
            return new RefStatus(remote, branch, 0);

        // Count how many commits the remote is ahead (requires the remote sha to be fetchable)
        // We can't count without fetching, so just report "behind" with -1
        return new RefStatus(remote, branch, -1);
    }

    public static void FetchRef(string remote, string branch, string repoRoot)
    {
        RunGit(["fetch", remote, branch], repoRoot);
    }

    /// <summary>
    /// Returns the commits in the range base..head (newest first), with full
    /// metadata including the multiline body. Uses ASCII unit/record separators
    /// (US 0x1f, RS 0x1e) so multiline bodies parse unambiguously.
    /// </summary>
    public static List<CommitInfo> GetCommits(string @base, string head, string repoRoot)
    {
        var raw = RunGit(["log", "--format=%H%x1f%s%x1f%an%x1f%aI%x1f%b%x1e", $"{@base}..{head}"], repoRoot);
        var result = new List<CommitInfo>();
        foreach (var record in raw.Split('\x1e'))
        {
            var trimmed = record.Trim('\n');
            if (trimmed.Length == 0) continue;
            var parts = trimmed.Split('\x1f', 5);
            if (parts.Length < 5) continue;
            result.Add(new CommitInfo(
                Hash: parts[0],
                Subject: parts[1],
                Body: parts[4].TrimEnd('\n'),
                Author: parts[2],
                Date: parts[3]));
        }
        return result;
    }

    /// <summary>
    /// Sentinel file-path prefix used to represent a commit message as a virtual
    /// diff file. Colons are illegal in Windows paths, so this can never collide
    /// with a real path under review.
    /// </summary>
    public const string CommitFilePrefix = "revue::commit::";

    /// <summary>
    /// Sentinel path for the draft PR description, which rides the same virtual
    /// -diff-file pipeline as commit messages.
    /// </summary>
    public const string PrFilePath = "revue::pr::draft";

    /// <summary>
    /// Recorded as a comment's commit when it was made against uncommitted work,
    /// where no commit contains the line being discussed.
    /// </summary>
    public const string WorkingTreeCommit = "working";

    /// <summary>
    /// The commit a comment is anchored to: the tip of the range being reviewed,
    /// or the commit itself when the comment targets a commit message. Line
    /// numbers drift as history is rewritten, so this is what lets a reader
    /// recover the exact text a comment was written against
    /// (<c>git show &lt;commit&gt;:&lt;file&gt;</c>).
    /// </summary>
    public static string? ResolveCommentCommit(string file, string @base, string head, string repoRoot)
    {
        if (file.StartsWith(CommitFilePrefix, StringComparison.Ordinal))
            return file[CommitFilePrefix.Length..];

        try
        {
            // Anchor to the newest commit in the range under review, so the sha
            // is always one the range actually contains. A range with no commits
            // (base == head, or nothing committed on the branch yet) is a pure
            // working-tree review: no commit holds the line.
            var sha = RunGit(["rev-list", "-1", $"{@base}..{head}"], repoRoot).Trim();
            return string.IsNullOrEmpty(sha) ? WorkingTreeCommit : sha;
        }
        catch { return null; }
    }

    /// <summary>
    /// Expands a possibly-abbreviated sha to its full form, falling back to the
    /// input when git can't resolve it.
    /// </summary>
    public static string ExpandSha(string sha, string repoRoot)
    {
        try
        {
            var full = RunGit(["rev-parse", "--verify", $"{sha}^{{commit}}"], repoRoot).Trim();
            return string.IsNullOrEmpty(full) ? sha : full;
        }
        catch { return sha; }
    }

    /// <summary>
    /// Builds the virtual diff file for the draft PR description: title on line
    /// 1, blank line 2, body from line 3, matching how commit messages are laid
    /// out so comment line numbers mean the same thing in both. Returns null
    /// when nothing has been drafted yet -- there's no entry to show.
    /// </summary>
    public static DiffFile? BuildPrMessageDiff(string repoRoot, string @base, string head)
    {
        var draft = PrDraftStore.Load(repoRoot);
        if (draft is null) return null;

        // Every entry must emit exactly one physical '+' line, or the hunk
        // header's line count lies. In inline layout all patches are handed to
        // diff2html as one document, so a malformed hunk here would derail
        // parsing of every file after it.
        var lines = new List<string> { Flatten(draft.Title) };
        if (!string.IsNullOrEmpty(draft.Body))
        {
            lines.Add("");
            lines.AddRange(Normalize(draft.Body).TrimEnd('\n').Split('\n'));
        }

        var sb = new System.Text.StringBuilder();
        sb.Append("diff --git a/").Append(PrFilePath).Append(" b/").Append(PrFilePath).Append('\n');
        sb.Append("new file mode 100644\n");
        sb.Append("--- /dev/null\n");
        sb.Append("+++ b/").Append(PrFilePath).Append('\n');
        sb.Append("@@ -0,0 +1,").Append(lines.Count).Append(" @@\n");
        foreach (var line in lines) sb.Append('+').Append(line).Append('\n');

        return new DiffFile(
            File: PrFilePath,
            Patch: sb.ToString(),
            Additions: lines.Count,
            Deletions: 0,
            Pr: new PrMeta(
                Title: Flatten(draft.Title),
                Generated: draft.Generated,
                GeneratedBy: draft.GeneratedBy,
                Stale: PrDraftStore.IsStale(draft, @base, head, GetCurrentBranch(repoRoot))));
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    // A single-line rendering: line breaks in a title would break the patch.
    private static string Flatten(string text) => Normalize(text).Replace('\n', ' ').Trim();

    /// <summary>
    /// Builds a virtual unified-diff file for each commit in base..head whose
    /// patch body is the commit message itself (one '+' line per message line).
    /// The frontend renders these through the same diff2html pipeline as real
    /// files and decorates the header using the attached CommitMeta.
    /// </summary>
    public static List<DiffFile> BuildCommitMessageDiffs(string @base, string head, string repoRoot)
    {
        var commits = GetCommits(@base, head, repoRoot);
        var result = new List<DiffFile>(commits.Count);
        foreach (var c in commits)
        {
            var lines = new List<string> { c.Subject };
            if (!string.IsNullOrEmpty(c.Body))
            {
                lines.Add("");
                lines.AddRange(c.Body.Split('\n'));
            }
            var file = CommitFilePrefix + c.Hash;
            var sb = new System.Text.StringBuilder();
            sb.Append("diff --git a/").Append(file).Append(" b/").Append(file).Append('\n');
            sb.Append("new file mode 100644\n");
            sb.Append("--- /dev/null\n");
            sb.Append("+++ b/").Append(file).Append('\n');
            sb.Append("@@ -0,0 +1,").Append(lines.Count).Append(" @@\n");
            foreach (var line in lines) sb.Append('+').Append(line).Append('\n');
            result.Add(new DiffFile(
                File: file,
                Patch: sb.ToString(),
                Additions: lines.Count,
                Deletions: 0,
                Commit: new CommitMeta(c.Hash, c.Subject, c.Author, c.Date)));
        }
        return result;
    }

    public static List<string> GetUntrackedFiles(string repoRoot)
    {
        var output = RunGit(["ls-files", "--others", "--exclude-standard"], repoRoot);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    /// <summary>
    /// Walks up from <paramref name="start"/> until it finds a directory
    /// containing a .git entry (dir for normal clones, file for worktrees) and
    /// returns that directory's full path. Throws if none is found.
    /// </summary>
    public static string FindRepoRoot(string start)
    {
        var p = new DirectoryInfo(Path.GetFullPath(start));
        while (true)
        {
            if (Directory.Exists(Path.Combine(p.FullName, ".git"))
                || File.Exists(Path.Combine(p.FullName, ".git")))
                return p.FullName;
            if (p.Parent == null)
                throw new InvalidOperationException($"No git repository found at or above {start}");
            p = p.Parent;
        }
    }

    /// <summary>
    /// Ensures the local-only .revue/ directory is excluded via
    /// .git/info/exclude (never .gitignore, which would be committed). Handles
    /// worktrees where .git is a file pointing at the real git dir.
    /// </summary>
    public static void EnsureRevueIgnored(string repoRoot)
    {
        const string entry = ".revue/";
        string gitDir;
        var dotGit = Path.Combine(repoRoot, ".git");
        if (File.Exists(dotGit))
        {
            // Worktree: .git is a file containing "gitdir: /path/to/git/dir"
            var content = File.ReadAllText(dotGit).Trim();
            if (content.StartsWith("gitdir:"))
                gitDir = Path.GetFullPath(content["gitdir:".Length..].Trim(), repoRoot);
            else
                return;
        }
        else if (Directory.Exists(dotGit))
        {
            gitDir = dotGit;
        }
        else
        {
            return;
        }

        var exclude = Path.Combine(gitDir, "info", "exclude");
        if (File.Exists(exclude))
        {
            var lines = File.ReadAllLines(exclude);
            if (lines.Any(l => l.Trim() == entry)) return;
            File.AppendAllText(exclude, $"\n{entry}\n");
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
            File.WriteAllText(exclude, $"{entry}\n");
        }
    }

    public static string GetUntrackedFileDiff(string file, string repoRoot)
    {
        var fullPath = Path.Combine(repoRoot, file.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(fullPath)) return "";
        var content = File.ReadAllText(fullPath);
        var lines = content.Split('\n');
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"diff --git a/{file} b/{file}");
        sb.AppendLine("new file mode 100644");
        sb.AppendLine("--- /dev/null");
        sb.AppendLine($"+++ b/{file}");
        sb.AppendLine($"@@ -0,0 +1,{lines.Length} @@");
        foreach (var line in lines)
            sb.AppendLine($"+{line}");
        return sb.ToString();
    }
}
