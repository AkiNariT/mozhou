#Requires -Version 7.4
<#
.SYNOPSIS
Run the released Windows core and a candidate core in separate processes against synthetic manuscripts.
.DESCRIPTION
Run on Windows (the original Windows assembly depends on WinSQLite). Creates a unique test folder
below TempRoot and leaves it available for inspection. The two assemblies must be trusted builds.
Use -Stage with -AssemblyPath and a dedicated fixture folder in CI to exchange books across operating systems.
#>
[CmdletBinding(DefaultParameterSetName='Local')]
param(
    [Parameter(Mandatory,ParameterSetName='Local')] [string] $WindowsCore,
    [Parameter(Mandatory,ParameterSetName='Local')] [string] $MacCore,
    [Parameter(Mandatory,ParameterSetName='CI')] [string] $AssemblyPath,
    [Parameter(Mandatory,ParameterSetName='CI')]
    [ValidateSet('windows-create','candidate-edit-create','windows-check-edit','candidate-check')]
    [string] $Stage,
    [string] $TempRoot = [IO.Path]::GetTempPath()
)
$ErrorActionPreference = 'Stop'
if ($PSCmdlet.ParameterSetName -eq 'Local') {
if (!$IsWindows) { throw 'Run this test on Windows to load the original WinSQLite dependency.' }
$windows = (Get-Item -LiteralPath $WindowsCore).FullName
$candidate = (Get-Item -LiteralPath $MacCore).FullName
if ((Get-FileHash -LiteralPath $windows).Hash -eq (Get-FileHash -LiteralPath $candidate).Hash) {
    throw 'Supply two distinct builds of Mozhou.Core.dll.'
}
$parent = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($TempRoot))
$root = New-Item -ItemType Directory -Path (Join-Path $parent.FullName ("mozhou-roundtrip-" + [guid]::NewGuid().ToString("N")))
Write-Output "Synthetic test files: $($root.FullName)"
}

# A fresh process prevents assembly unification from reusing the first version in the second stage.
$runStage = {
    param([string] $dll, [string] $folder, [string] $step)
    $ErrorActionPreference = 'Stop'
    $env:TEMP = $env:TMP = $folder
    $loaded = [Reflection.Assembly]::LoadFrom($dll)
    if ($loaded.Location -ne $dll -or $loaded.GetName().Name -ne 'Mozhou.Core') { throw 'Unexpected assembly' }
    Write-Output "$step SHA256=$((Get-FileHash -LiteralPath $loaded.Location).Hash)"
    $png = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP46mcOAAO2AXvHqDJsAAAAAElFTkSuQmCC'
    $line = '序章   Héloïse   e' + [char]0x301 + [char]9 + '夜航 🌙' + [char]13 + [char]10 + '海风，旧桥。' + [char]10
    $baseText = $line * 512
    $chat = '[{"Role":"user","Text":"谁在桥边？","Complete":true},{"Role":"assistant","Text":"闻雪。","ServiceId":"local","Complete":false}]'
    $changedChat = $chat.Replace('闻雪。','闻雪与许澜。')

    function Assert-Exchange([bool]$ok, [string]$what) {
        if (!$ok) { throw "$step / $name / $what" }
    }

    function Test-Fixture($store, $book, $revision, $expectedChat) {
        Assert-Exchange ($book.FormatVersion -eq 3 -and $book.Title -ceq '夜航档案') 'format and title'
        $entries = $book.Entries
        Assert-Exchange ($entries.Count -eq 8 -and $entries[0].Content.Equals($baseText + $revision)) 'Unicode, tabs and mixed line endings'
        Assert-Exchange ($entries[0].Group -ceq '卷一' -and $entries[0].Tags -ceq '风,海' -and $entries[1].Summary -ceq '回到旧桥') 'metadata'
        $edge = $book.Relations[0]
        Assert-Exchange ($book.Relations.Count -eq 1 -and $edge.FromId -ceq $entries[2].Id -and $edge.ToId -ceq $entries[3].Id -and
            $edge.Label -ceq '同窗' -and $edge.Note -ceq '初雪' -and $entries[2].X -eq 77.25) 'directed relationship and coordinates'
        $image = $entries[2].Images[0]
        $bytes = [IO.File]::ReadAllBytes($store.Images.ResolvePath($image))
        Assert-Exchange ([Convert]::ToBase64String($bytes) -ceq $png -and $image.LookName -ceq '初见' -and
            $image.Outfit -ceq '长袍' -and $image.Hairstyle -ceq '短发') 'image content and costume'
        Assert-Exchange ($entries[4].Kind -ceq 'memory' -and $entries[4].Content -ceq '银铃' -and
            $entries[5].Kind -ceq 'world' -and $entries[5].Title -ceq '北港') 'memory and world'
        $planner = [Mozhou.Core.StoryPlanner]::new($book, $entries[1].Id)
        $event = $planner.Rows($false)[0]
        $clue = $planner.Rows($true)[0]
        Assert-Exchange ($event.Source.Id -ceq $entries[0].Id -and $clue.Source.Id -ceq $entries[0].Id -and
            $clue.Due.Id -ceq $entries[1].Id -and $clue.State.ToString() -ceq 'Due') 'timeline and foreshadowing'
        Assert-Exchange ([Text.Encoding]::UTF8.GetString($store.ReadChat()).Equals($expectedChat)) 'chat survives manuscript recovery'
        Assert-Exchange ($store.ListHistory().Count -eq 30) '30 history revisions'
        if ($store.IsDocument) {
            $data = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($store.Location))
            Assert-Exchange ($data.Contains([char]0 + 'MZHIST' + [char]1)) 'Brotli history marker'
        }
    }

    function New-Fixture($store) {
        $book = [Mozhou.Core.NovelProject]::new()
        $book.Title = '夜航档案'
        foreach ($kind in 'chapter','chapter','character','character','memory','world') {
            $book.Entries.Add([Mozhou.Core.ProjectContent]::CreateEntry($kind))
        }
        $e = $book.Entries
        $e[0].Group = '卷一'
        $e[0].Tags = '风,海'
        $e[1].Summary = '回到旧桥'
        $e[2].Title = '闻雪'
        $e[2].X = 77.25
        $e[3].Title = '许澜'
        $edge = [Mozhou.Core.CharacterRelation]::new()
        $edge.FromId = $e[2].Id
        $edge.ToId = $e[3].Id
        $edge.Label = '同窗'
        $edge.Note = '初雪'
        $book.Relations.Add($edge)
        $e[4].Content = '银铃'
        $e[5].Title = '北港'
        # PowerShell converts ordinary $null to the empty string for string parameters.
        $none = [System.Management.Automation.Language.NullString]::Value
        $event = [Mozhou.Core.StoryFields]::new('相遇','春天','','河岸',$e[0].Id,$none,$false,$none)
        $clue = [Mozhou.Core.StoryFields]::new('银铃','','','取回',$e[0].Id,$e[1].Id,$false,$none)
        $null = [Mozhou.Core.StoryPlanner]::Save($book,$false,$none,$event)
        $null = [Mozhou.Core.StoryPlanner]::Save($book,$true,$none,$clue)
        $picture = Join-Path $folder "$name.png"
        [IO.File]::WriteAllBytes($picture,[Convert]::FromBase64String($png))
        $image = $store.Images.Import($picture)
        $image.LookName = '初见'
        $image.Outfit = '长袍'
        $image.Hairstyle = '短发'
        $e[2].Images.Add($image)
        foreach ($revision in 0..31) {
            $e[0].Content = $baseText + $revision
            $store.Save($book)
        }
        $store.SaveChat([Text.Encoding]::UTF8.GetBytes($chat))
        Test-Fixture $store $book 31 $chat
    }

    function Edit-Fixture($store) {
        $book = $store.Load()
        Test-Fixture $store $book 31 $chat
        $older = $store.ListHistory()[9]
        Assert-Exchange ($store.ReadChapterHistory($older)[0].Content.Equals($baseText + 21)) 'preview revision 21'
        $book.Entries[0].Content = $baseText + 32
        $store.Save($book)
        $store.SaveChat([Text.Encoding]::UTF8.GetBytes($changedChat))
        Test-Fixture $store ($store.RestoreHistory($older)) 21 $changedChat
        Test-Fixture $store ($store.RestorePrevious()) 32 $changedChat
    }

    function Confirm-Fixture($store) {
        Test-Fixture $store ($store.Load()) 32 $changedChat
        # Find a revision created by the other assembly and recover it here.
        $found = $false
        foreach ($key in $store.ListHistory()) {
            if ($store.ReadChapterHistory($key)[0].Content.Equals($baseText + 32)) {
                $found = $true
                break
            }
        }
        Assert-Exchange $found 'new archive readable by original writer'
        $latest = $store.ListHistory()[0]
        Test-Fixture $store ($store.RestoreHistory($latest)) 21 $changedChat
        Test-Fixture $store ($store.RestorePrevious()) 32 $changedChat
    }

    # Check the new metadata across an actual v0.9.1 edit, independent of
    # the history fixtures so their expected revision numbers stay stable.
    if ($step -ne 'windows-create') {
        $desk = [Mozhou.Core.ProjectStore]::new((Join-Path $folder '章节工作区.mozhou'))
        try {
            if ($step -eq 'candidate-edit-create') {
                $draft = [Mozhou.Core.ProjectContent]::CreateDemo()
                $removed = [Mozhou.Core.ProjectContent]::CreateEntry('chapter')
                $removed.Title = '撤回章节'
                $removed.Content = '回收站内容 🌊'
                $draft.Entries.Add($removed)
                [Mozhou.Core.ChapterDesk]::SetStatus($draft.Entries[0],2)
                [Mozhou.Core.ChapterDesk]::Recycle($draft,$removed.Id)
                $desk.Save($draft)
            } elseif ($step -eq 'windows-check-edit') {
                $draft = $desk.Load()
                if ($draft.Entries[-1].Kind -ne 'chapter-bin') { throw 'Legacy reader lost chapter bin' }
                $draft.Entries[0].Content = '旧版 Windows 续写'
                $desk.Save($draft)
            } else {
                $draft = $desk.Load()
                if ([Mozhou.Core.ChapterDesk]::Status($draft.Entries[0]) -ne 2) { throw 'Lost final status' }
                [Mozhou.Core.ChapterDesk]::Restore($draft,$draft.Entries[-1].Id)
                $desk.Save($draft)
                $draft = $desk.Load()
                if ($draft.Entries[0].Content -ne '旧版 Windows 续写' -or $draft.Entries[-1].Kind -ne 'chapter' -or
                    $draft.Entries[-1].Content -ne '回收站内容 🌊') { throw 'Chapter recovery failed' }
            }
            Write-Output "PASS $step chapter status and bin"
        } finally { $desk.Dispose() }
    }
    $jobs = switch ($step) {
        'windows-create' { @{windows='create'} }
        'candidate-edit-create' { @{windows='edit'; candidate='create'} }
        'windows-check-edit' { @{windows='check'; candidate='edit'} }
        'candidate-check' { @{candidate='check'} }
    }
    foreach ($origin in $jobs.Keys) {
        foreach ($name in "$origin 稿件.mozhou", "$origin 旧目录") {
            $store = [Mozhou.Core.ProjectStore]::new((Join-Path $folder $name))
            try {
                switch ($jobs[$origin]) {
                    'create' { New-Fixture $store }
                    'edit' { Edit-Fixture $store }
                    'check' { Confirm-Fixture $store }
                }
                Write-Output "PASS $step $($jobs[$origin]) $name"
            }
            finally { $store.Dispose() }
        }
    }
}

if ($PSCmdlet.ParameterSetName -eq 'CI') {
    if (!$PSBoundParameters.ContainsKey('TempRoot')) { throw 'Specify a dedicated test directory.' }
    $root = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($TempRoot))
    if ($Stage -eq 'windows-create' -and (Get-ChildItem -LiteralPath $root.FullName -Force)) { throw 'Use a new test directory.' }
    & $runStage (Get-Item -LiteralPath $AssemblyPath).FullName $root.FullName $Stage
    return
}
$pwsh = (Get-Command pwsh -CommandType Application | Select-Object -First 1).Source
foreach ($step in 'windows-create','candidate-edit-create','windows-check-edit','candidate-check') {
    $dll = if ($step.StartsWith('windows')) { $windows } else { $candidate }
    & $pwsh -NoProfile -NonInteractive -Command $runStage -Args @($dll,$root.FullName,$step)
    if ($LASTEXITCODE -ne 0) { throw "Manuscript exchange failed at $step." }
}
