# One-shot adaptation script: CCGS skills are written for Claude Code, which
# expands `!`bash ...`` inline before the model ever sees the body. DSH does no
# shell interpolation, so the line arrives verbatim and whatever it would have
# produced -- the resolved config, a commit list -- is simply absent.
#
# Scope: the copies under .agents/skills only. The upstream source in
# .claude/skills and the aaa/policy checkouts are left untouched.
#
# Idempotent: the patterns below no longer match once a file is converted.

$ErrorActionPreference = 'Stop'
$skillsRoot = Join-Path $PSScriptRoot 'skills'
$repoRoot   = Split-Path $PSScriptRoot -Parent
$gitBash    = 'C:\Program Files\Git\bin\bash.exe'
$helper     = '.claude/hooks/yaml-helper.sh'

# `${CLAUDE_SKILL_DIR}/../../hooks/` no longer resolves: the skills now live
# under .agents/skills/<name>/, so `../../hooks` would be .agents/hooks, which
# does not exist. The helper stays at .claude/hooks/, so the new command names
# it explicitly against the repo root. Git Bash wants /d/... not /D:/....
$repoBashPath = '/' + $repoRoot.Substring(0, 1).ToLower() + $repoRoot.Substring(2).Replace('\', '/')

# LITERAL here-strings. An expandable one would eat the backticks: ` is the
# escape character in PowerShell, so a ``` fence collapses to a lone backtick.
# Interpolation happens through .Replace() on explicit placeholders instead.
$configTemplate = @'
<!-- dsh-adapt -->
> **[DSH 适配 · 必读]** Claude Code 会在展开本文件时自动执行下面这一行；**DSH 不做任何 shell 插值**，所以配置不会自动注入。
>
> ```powershell
> & "__BASH__" -lc "cd __REPO__ && bash __HELPER__ resolve_config --keys __KEYS__"
> ```
>
> Claude Code 里被展开的那一行是：``bash "${CLAUDE_SKILL_DIR}/../../hooks/yaml-helper.sh" resolve_config --keys __KEYS__``
>
> **执行本 skill 的任何步骤之前**，先运行上面那条 PowerShell 命令，把 stdout 原样当作「Resolved config」使用。若输出为空，按 `.claude/docs/config-resolution.md` 记录的默认值继续，不要自行猜测。
'@

$dataTemplate = @'
<!-- dsh-adapt -->
> **[DSH 适配]** Claude Code 会把下面这一行自动替换成命令输出；**DSH 不执行它**。请自行运行并把输出读进上下文：
>
> ```powershell
> __CMD__
> ```
>
> 原本被替换掉的那一行是：``__ORIG__``
'@

function New-ConfigBlock([string]$keys) {
    $t = $configTemplate
    $t = $t.Replace('__BASH__',  $gitBash)
    $t = $t.Replace('__REPO__',  $repoBashPath)
    $t = $t.Replace('__HELPER__', $helper)
    $t = $t.Replace('__KEYS__',  $keys)
    return $t
}

function New-DataBlock([string]$psCmd, [string]$orig) {
    $t = $dataTemplate
    $t = $t.Replace('__CMD__',  $psCmd)
    $t = $t.Replace('__ORIG__', $orig)
    return $t
}

# --- pass 1: the config resolver -------------------------------------------
# ${CLAUDE_SKILL_DIR}/../../hooks/yaml-helper.sh is CCGS's only config bootstrap.
$configPattern = '(?m)^!`bash "\$\{CLAUDE_SKILL_DIR\}/\.\./\.\./hooks/yaml-helper\.sh" resolve_config --keys (?<keys>[^`]+)`\s*$'

# --- pass 2: inline data probes --------------------------------------------
# Five skills embed a git/ls listing whose output the body then talks about
# ("Recent commits:" followed by nothing useful). Exact-match map rather than a
# general rewrite: these are POSIX shell, and each needs its own PowerShell
# equivalent. `2>/dev/null` and `head` do not exist in PowerShell.
$probeHelp = @'
$sprint = Get-ChildItem production/sprints/*.md -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
"Latest sprint: " + $(if ($sprint) { $sprint.Name } else { 'none' })
$active = Get-Content production/session-state/active.md -TotalCount 5 -ErrorAction SilentlyContinue
"Session state: " + $(if ($active) { $active -join ' | ' } else { 'none' })
'@

$dataMap = @{
    'git log --oneline -30 2>/dev/null || true' =
        'git log --oneline -30 2>$null'
    'git tag --list --sort=-v:refname 2>/dev/null | head -5' =
        'git tag --list --sort=-v:refname 2>$null | Select-Object -First 5'
    'ls production/sprints/ 2>/dev/null || echo "(no production/sprints/ directory yet)"' =
        'Get-ChildItem production/sprints/ -Name -ErrorAction SilentlyContinue'
    'echo "Latest sprint: $(ls -t production/sprints/*.md 2>/dev/null | head -1 || echo ''none'')"; echo "Session state: $(head -5 production/session-state/active.md 2>/dev/null || echo ''none'')"' =
        $probeHelp
}

$dataPattern = '(?m)^!`(?<cmd>[^`\r\n]+)`\s*$'

# ReadAllText/WriteAllText rather than Get-Content/Set-Content: PS 5.1's
# `-Encoding UTF8` writes a BOM, and a BOM in front of the opening `---` makes
# the frontmatter parser miss the whole block.
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

$configDone = 0
$dataDone   = 0
$missing    = @()

foreach ($skill in Get-ChildItem $skillsRoot -Directory) {
    $file = Join-Path $skill.FullName 'SKILL.md'
    if (-not (Test-Path $file)) { $missing += ($skill.Name + ': no SKILL.md'); continue }

    $text = [System.IO.File]::ReadAllText($file)

    $m = [regex]::Match($text, $configPattern)
    if ($m.Success) {
        $keys = $m.Groups['keys'].Value.Trim()
        $text = $text.Remove($m.Index, $m.Length).Insert($m.Index, (New-ConfigBlock $keys))
        $configDone++
    }

    # Re-scan after pass 1 so the config block's own quoted echo of the original
    # line is not mistaken for a probe to rewrite. Loop rather than Match: one
    # skill can carry several probes (changelog has both a commit list and a
    # tag list), and a single pass would silently leave the rest behind.
    while ($true) {
        $d = [regex]::Match($text, $dataPattern)
        if (-not $d.Success) { break }
        $cmd = $d.Groups['cmd'].Value.Trim()
        if (-not $dataMap.ContainsKey($cmd)) {
            $missing += ($skill.Name + ': unmapped probe -> ' + $cmd)
            break
        }
        $text = $text.Remove($d.Index, $d.Length).Insert($d.Index, (New-DataBlock $dataMap[$cmd] $cmd))
        $dataDone++
    }

    [System.IO.File]::WriteAllText($file, $text, $utf8NoBom)
}

Write-Output ('config blocks rewritten: ' + $configDone)
Write-Output ('data probes rewritten : ' + $dataDone)
if ($missing.Count) { Write-Output 'needs a human:'; $missing | ForEach-Object { '  ' + $_ } }

# --- pass 3: sibling-skill paths -------------------------------------------
# CCGS skills cross-reference each other by their install location
# (`.claude/skills/gate-check/references/gate-polish.md`). The skills moved to
# .agents/skills, so every one of those now points at the untouched upstream
# copy instead of the adapted one. Rewrite the prefix only -- `.claude/docs`,
# `.claude/rules` and `.claude/scripts` did not move and must stay as they are.
$pathFixed = 0
foreach ($skill in Get-ChildItem $skillsRoot -Directory) {
    $file = Join-Path $skill.FullName 'SKILL.md'
    if (-not (Test-Path $file)) { continue }
    $text = [System.IO.File]::ReadAllText($file)
    if ($text -notlike '*.claude/skills/*') { continue }
    $new = $text.Replace('.claude/skills/', '.agents/skills/')
    [System.IO.File]::WriteAllText($file, $new, $utf8NoBom)
    $pathFixed++
}
Write-Output ('sibling paths repointed : ' + $pathFixed)

# --- pass 4: the hook path frontmatter -------------------------------------
# Pass 3 also rewrote the `allowed-tools` glob, which is a sibling path of the
# same shape but points at the hook, not at a skill. Repointed, it reads
# `.agents/skills/<name>/../../hooks/` = `.agents/hooks/`, which does not exist.
# Name the helper where it actually is; the pattern stays true on either host.
$hookFixed = 0
$hookPattern = New-Object System.Text.RegularExpressions.Regex '\.agents/skills/[^/]+/\.\./\.\./hooks/yaml-helper\.sh'
foreach ($skill in Get-ChildItem $skillsRoot -Directory) {
    $file = Join-Path $skill.FullName 'SKILL.md'
    if (-not (Test-Path $file)) { continue }
    $text = [System.IO.File]::ReadAllText($file)
    if (-not $hookPattern.IsMatch($text)) { continue }
    [System.IO.File]::WriteAllText($file, $hookPattern.Replace($text, '.claude/hooks/yaml-helper.sh'), $utf8NoBom)
    $hookFixed++
}
Write-Output ('hook paths repointed    : ' + $hookFixed)

$leftover = @()
foreach ($skill in Get-ChildItem $skillsRoot -Directory) {
    $file = Join-Path $skill.FullName 'SKILL.md'
    if (-not (Test-Path $file)) { continue }
    if ([System.IO.File]::ReadAllText($file) -match '(?m)^!`') { $leftover += $skill.Name }
}
if ($leftover.Count) {
    Write-Output 'UNCONVERTED:'
    $leftover | ForEach-Object { '  ' + $_ }
} else {
    Write-Output 'no bare interpolation lines remain'
}
