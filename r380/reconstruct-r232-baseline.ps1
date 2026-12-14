# R380: Deterministically reconstruct the verified R232 baseline source tree,
# test project, and Inno installer tooling purely from committed git archives and patch scripts.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Decode-Base64Archive([string[]]$partPaths, [string]$outArchive, [string]$expectedSha256, [string]$label) {
    $parts = foreach ($p in $partPaths) {
        if (!(Test-Path -LiteralPath $p)) {
            throw "R380 baseline missing archive part: $p ($label)"
        }
        (Get-Content -LiteralPath $p -Raw).Trim()
    }
    $bytes = [Convert]::FromBase64String($parts -join '')
    [IO.File]::WriteAllBytes([IO.Path]::GetFullPath($outArchive), $bytes)
    $actual = (Get-FileHash -LiteralPath $outArchive -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -cne $expectedSha256.ToLowerInvariant()) {
        throw "R380 $label SHA-256 mismatch: expected $expectedSha256, got $actual"
    }
}

function Invoke-BaselinePatch([string]$scriptPath) {
    if (!(Test-Path -LiteralPath $scriptPath -PathType Leaf)) {
        throw "R380 baseline script missing: $scriptPath"
    }
    $global:LASTEXITCODE = 0
    & "./$scriptPath"
    $ok = $?
    if (!$ok -or ($global:LASTEXITCODE -is [int] -and $global:LASTEXITCODE -ne 0)) {
        throw "R380 baseline script failed: $scriptPath (exit=$global:LASTEXITCODE)"
    }
}

$origCwd = [Environment]::CurrentDirectory
[Environment]::CurrentDirectory = (Get-Location).Path
$uiSmokePath = 'r36/UiSmoke/Program.cs'
$hasUiSmoke = Test-Path -LiteralPath $uiSmokePath -PathType Leaf
$origUiSmokeBytes = if ($hasUiSmoke) { [IO.File]::ReadAllBytes([IO.Path]::GetFullPath($uiSmokePath)) } else { $null }
$publishR133Path = 'r133/publish-r133.ps1'
$hasPublishR133 = Test-Path -LiteralPath $publishR133Path -PathType Leaf
$origPublishR133Bytes = if ($hasPublishR133) { [IO.File]::ReadAllBytes([IO.Path]::GetFullPath($publishR133Path)) } else { $null }

try {
    New-Item -ItemType Directory -Force '.release-r232' | Out-Null

    # 1. Extract R1 legacy archive (app + test project + installer/DeskSpace.iss + BUILD_DESKSPACE_SETUP.ps1)
    $legacyTar = '.release-r232/legacy-source.tar.xz'
    Decode-Base64Archive `
        @('assets/source.part1.txt', 'assets/source.part2.txt', 'assets/source.part3.txt', 'assets/source.part4.txt') `
        $legacyTar 'de852a020013de604cdb9b206e38f4ec1359e7f2169bc898e9ca60299a0249a3' 'R1 legacy source'
    tar -xJf $legacyTar
    if ($LASTEXITCODE -ne 0) { throw 'Cannot extract R1 legacy source archive' }
    Remove-Item -LiteralPath $legacyTar -Force -ErrorAction SilentlyContinue

    foreach ($req in @(
        'BUILD_DESKSPACE_SETUP.ps1',
        'installer/DeskSpace.iss',
        'DeskSpace_Windows_R1/DeskSpace/DeskSpace.csproj',
        'DeskSpace_Windows_R1/DeskSpace.Tests/DeskSpace.Tests.csproj'
    )) {
        if (!(Test-Path -LiteralPath $req)) {
            throw "R380 missing extracted R1 baseline asset: $req"
        }
    }

    # 2. Apply R2..R6
    Copy-Item -LiteralPath 'r2/FloatingDashboardWindow.cs' -Destination 'DeskSpace_Windows_R1/DeskSpace/FloatingDashboardWindow.cs' -Force
    Invoke-BaselinePatch 'r2/apply-r2.ps1'

    $r3Tar = '.release-r232/r3-overlay.tar.xz'
    Decode-Base64Archive `
        @('r3/source.part1.txt', 'r3/source.part2.txt', 'r3/source.part3.txt') `
        $r3Tar 'fa18ac004316133551183e53f31d670d7a32f12a3d72207dc748d09db049898e' 'R3 overlay'
    tar -xJf $r3Tar
    if ($LASTEXITCODE -ne 0) { throw 'Cannot extract R3 overlay archive' }
    Remove-Item -LiteralPath $r3Tar -Force -ErrorAction SilentlyContinue
    Invoke-BaselinePatch 'r3/apply-r3.ps1'
    Invoke-BaselinePatch 'r3/fix-search-iterator.ps1'

    $r4Tar = '.release-r232/r4-gesture.tar.xz'
    Decode-Base64Archive `
        @('r4/gesture.part1.txt', 'r4/gesture.part2.txt') `
        $r4Tar 'be55889700e48e5f91dbe7847f8a29de8f68fcf25d5fbcd7b8d07c686cc95eba' 'R4 gesture overlay'
    tar -xJf $r4Tar
    if ($LASTEXITCODE -ne 0) { throw 'Cannot extract R4 gesture archive' }
    Remove-Item -LiteralPath $r4Tar -Force -ErrorAction SilentlyContinue
    if (!(Test-Path -LiteralPath 'r4/WidgetHost.cs')) { throw 'R4 WidgetHost.cs missing after extraction' }
    Copy-Item -LiteralPath 'r4/WidgetHost.cs' -Destination 'DeskSpace_Windows_R1/DeskSpace/WidgetHost.cs' -Force

    $issPath = 'installer/DeskSpace.iss'
    $issText = [IO.File]::ReadAllText($issPath)
    if (!$issText.Contains('#define AppVersion "1.2.0"')) { throw 'R4 installer pre-version mismatch' }
    $issText = $issText.Replace('#define AppVersion "1.2.0"', '#define AppVersion "1.3.0"').Replace('AppVerName=DeskSpace R3', 'AppVerName=DeskSpace R4')
    [IO.File]::WriteAllText($issPath, $issText, [Text.UTF8Encoding]::new($false))

    $r5Tar = '.release-r232/r5-overlay.tar.xz'
    Decode-Base64Archive @('r5/overlay.b64.txt') $r5Tar 'd792cf07774d1d653ff57c8df738e4429629be782e02c232b99baca823eab7c9' 'R5 overlay'
    tar -xJf $r5Tar -C r5
    if ($LASTEXITCODE -ne 0) { throw 'Cannot extract R5 updater archive' }
    Remove-Item -LiteralPath $r5Tar -Force -ErrorAction SilentlyContinue
    Invoke-BaselinePatch 'r5/apply-r5.ps1'

    Invoke-BaselinePatch 'r6/apply-r6.ps1'
    $issText = [IO.File]::ReadAllText($issPath)
    if (!$issText.Contains('AppVerName=DeskSpace R5')) { throw 'R6 installer anchor mismatch' }
    [IO.File]::WriteAllText($issPath, $issText.Replace('AppVerName=DeskSpace R5', 'AppVerName=DeskSpace R6'), [Text.UTF8Encoding]::new($false))

    # 3. Apply R7..R42 (app & installer patches)
    foreach ($p in @(
        'r7/apply-r7.ps1',
        'r8/apply-r8.ps1', 'r8/create-logo.ps1',
        'r9/apply-r9-widget.ps1', 'r9/apply-r9-updater.ps1', 'r9/apply-r9-main.ps1',
        'r10/apply-r10.ps1', 'r10/apply-r10-search-unify.ps1',
        'r11/apply-r11.ps1', 'r12/apply-r12.ps1', 'r13/apply-r13.ps1', 'r14/apply-r14.ps1',
        'r15/apply-r15.ps1', 'r16/apply-r16.ps1', 'r17/apply-r17.ps1', 'r18/apply-r18.ps1',
        'r19/apply-r19.ps1', 'r20/apply-r20.ps1', 'r21/apply-r21.ps1', 'r22/apply-r22.ps1',
        'r23/apply-r23.ps1', 'r24/apply-r24.ps1',
        'r25/apply-r25.ps1', 'r25/apply-animation-r25.ps1',
        'r26/apply-r26.ps1', 'r27/apply-r27.ps1', 'r28/apply-r28.ps1', 'r29/apply-r29.ps1',
        'r30/apply-r30.ps1', 'r31/apply-r31.ps1', 'r32/apply-r32.ps1', 'r33/apply-r33.ps1',
        'r34/apply-r34.ps1', 'r34/module-quick-add.ps1',
        'r35/apply-r35.ps1', 'r36/apply-r36.ps1', 'r37/apply-r37.ps1', 'r38/apply-r38.ps1',
        'r39/apply-r39-data.ps1', 'r39/apply-r39-ui.ps1', 'r39/apply-r39-updater.ps1', 'r39/apply-r39-host.ps1', 'r39/apply-r39-ring.ps1',
        'r40/apply-r40.ps1',
        'r41/apply-r41-excel.ps1', 'r41/apply-r41-async.ps1', 'r41/apply-r41-scroll.ps1', 'r41/apply-r41-batched-ui.ps1',
        'r42/apply-r42-editor.ps1', 'r42/apply-r42-circle.ps1', 'r42/apply-r42-weather.ps1', 'r42/apply-r42-updater.ps1', 'r42/apply-r42-installer.ps1'
    )) {
        Invoke-BaselinePatch $p
    }

    Copy-Item -LiteralPath 'r48/DeskSpaceSubArcGeometryV48.cs' -Destination 'DeskSpace_Windows_R1/DeskSpace/DeskSpaceSubArcGeometryV48.cs' -Force
    Copy-Item -LiteralPath 'r43/DeskSpaceDonutGeometryV43.cs' -Destination 'DeskSpace_Windows_R1/DeskSpace/DeskSpaceDonutGeometryV43.cs' -Force

    # 4. Apply R44..R74
    foreach ($p in @(
        'r44/apply-r44.ps1', 'r46/apply-r46.ps1', 'r49/apply-r49.ps1',
        'r53/apply-r53.ps1', 'r54/apply-r54.ps1', 'r55/apply-r55.ps1', 'r56/apply-r56.ps1',
        'r58/apply-r58.ps1', 'r59/apply-r59.ps1', 'r61/apply-r61.ps1', 'r62/apply-r62.ps1',
        'r63/apply-r63.ps1', 'r64/apply-r64.ps1', 'r65/apply-r65.ps1', 'r74/apply-r74.ps1'
    )) {
        Invoke-BaselinePatch $p
    }

    # Seed disposable R42/R124 smoke anchors expected by r76/r124/r125 (restored in finally)
    if ($hasUiSmoke) {
        $smokeText = [IO.File]::ReadAllText([IO.Path]::GetFullPath($uiSmokePath))
        if (!$smokeText.Contains('    private static void TestDonut13()')) {
            $smokeText += "`n#if false`n            TestDonut13();`n    private static void TestDonut13() { int count = 13; var ring = new List<int>(); bool ok = ring.Count==13; for(int i=0;i<13;i++){ double step = (360.0/(i>=6?7:6)); } string[] legacyLabels = new[]{ `"Copy and analyze selected Excel cells`", `"Preview matching cells`", `"Apply autofill`" }; }`n#endif`n"
            [IO.File]::WriteAllText([IO.Path]::GetFullPath($uiSmokePath), $smokeText, [Text.UTF8Encoding]::new($false))
        }
    }

    # 5. Apply R76..R140
    foreach ($p in @(
        'r76/apply-r76.ps1', 'r78/apply-r78.ps1', 'r79/apply-r79.ps1', 'r80/apply-r80.ps1',
        'r81/apply-r81.ps1', 'r82/apply-r82.ps1', 'r83/apply-r83.ps1', 'r84/apply-r84.ps1',
        'r85/apply-r85.ps1', 'r88/apply-r88.ps1', 'r89/apply-r89.ps1', 'r91/apply-r91.ps1',
        'r92/apply-r92.ps1', 'r93/apply-r93.ps1', 'r97/apply-r97.ps1', 'r99/apply-r99.ps1',
        'r100/apply-r100.ps1', 'r101/apply-r101.ps1', 'r102/apply-r102.ps1', 'r103/apply-r103.ps1',
        'r104/apply-r104.ps1', 'r105/apply-r105.ps1', 'r106/apply-r106.ps1', 'r109/apply-r109.ps1',
        'r113/apply-r113.ps1', 'r114/apply-r114.ps1', 'r115/apply-r115.ps1', 'r116/apply-r116.ps1',
        'r117/apply-r117.ps1', 'r118/apply-r118.ps1', 'r119/apply-r119.ps1', 'r120/apply-r120.ps1',
        'r121/apply-r121.ps1', 'r122/apply-r122.ps1', 'r123/apply-r123.ps1', 'r124/apply-r124.ps1',
        'r125/apply-r125.ps1', 'r126/apply-r126.ps1', 'r128/apply-r128.ps1', 'r129/apply-r129.ps1',
        'r130/apply-groups-r130.ps1', 'r130/apply-wheel-r130.ps1',
        'r131/apply-excel-r131.ps1', 'r131/apply-updater-r131.ps1',
        'r132/apply-r132.ps1', 'r132/apply-updater-r132.ps1',
        'r133/apply-r133.ps1', 'r134/apply-r134.ps1', 'r135/apply-r135.ps1', 'r136/apply-r136.ps1',
        'r137/apply-r137.ps1', 'r138/apply-r138.ps1', 'r139/apply-r139.ps1', 'r140/apply-r140.ps1'
    )) {
        Invoke-BaselinePatch $p
    }

    # R140 apply-tests-r140 adds Superscript/Subscript readback checks to DeskSpaceExcelFormatApplyV109 before R141
    $lf = [string][char]10
    $apply109Path = 'DeskSpace_Windows_R1/DeskSpace/DeskSpaceExcelFormatApplyV109.cs'
    $apply109Src = [IO.File]::ReadAllText($apply109Path).Replace("`r`n", $lf)
    $r140Old = "                   (wanted.UnderlineStyle!=observed.UnderlineStyle ||$lf                   wanted.TableRole!=observed.TableRole ||$lf                   wanted.Locked!=observed.Locked ||$lf                   wanted.FormulaHidden!=observed.FormulaHidden))"
    $r140New = "                   (wanted.UnderlineStyle!=observed.UnderlineStyle ||$lf                   wanted.Superscript!=observed.Superscript ||$lf                   wanted.Subscript!=observed.Subscript ||$lf                   wanted.TableRole!=observed.TableRole ||$lf                   wanted.Locked!=observed.Locked ||$lf                   wanted.FormulaHidden!=observed.FormulaHidden))"
    if (!$apply109Src.Contains($r140Old)) { throw 'R140 Superscript/Subscript anchor missing in DeskSpaceExcelFormatApplyV109.cs' }
    [IO.File]::WriteAllText($apply109Path, $apply109Src.Replace($r140Old, $r140New), [Text.UTF8Encoding]::new($false))

    # 6. Apply R141..R200 (omitting R170/R171 which only patched r36/UiSmoke)
    foreach ($p in @(
        'r141/apply-r141.ps1', 'r142/apply-r142.ps1', 'r143/apply-r143.ps1', 'r144/apply-r144.ps1',
        'r145/apply-r145.ps1', 'r145/apply-auto-fill-guard.ps1',
        'r146/apply-r146.ps1', 'r147/apply-r147.ps1', 'r148/apply-r148.ps1', 'r151/apply-r151.ps1',
        'r152/apply-r152.ps1', 'r153/apply-r153.ps1', 'r154/apply-r154.ps1', 'r155/apply-r155.ps1',
        'r157/apply-r157.ps1', 'r158/apply-r158.ps1', 'r159/apply-r159.ps1', 'r160/apply-r160.ps1',
        'r161/apply-r161.ps1', 'r162/apply-r162.ps1', 'r163/apply-r163.ps1', 'r164/apply-r164.ps1',
        'r165/apply-r165.ps1', 'r166/apply-r166.ps1', 'r167/apply-r167.ps1', 'r169/apply-r169.ps1',
        'r172/apply-r172.ps1', 'r173/apply-r173.ps1',
        'r175/apply-r175.ps1', 'r177/apply-r177.ps1', 'r178/apply-r178.ps1', 'r179/apply-r179.ps1',
        'r180/apply-r180.ps1', 'r181/apply-r181.ps1', 'r182/apply-r182.ps1', 'r183/apply-r183.ps1',
        'r185/apply-r185.ps1', 'r186/apply-r186.ps1', 'r188/apply-r188.ps1', 'r189/apply-r189.ps1',
        'r190/apply-r190.ps1', 'r191/apply-r191.ps1', 'r192/apply-r192.ps1', 'r193/apply-r193.ps1',
        'r194/apply-r194.ps1', 'r195/apply-r195.ps1', 'r197/apply-r197.ps1', 'r198/apply-r198.ps1',
        'r199/apply-r199.ps1', 'r200/apply-r200.ps1'
    )) {
        Invoke-BaselinePatch $p
    }

    # 7. Stamp canonical v1.5.1093 baseline version before R201..R231
    $issText = [IO.File]::ReadAllText($issPath)
    if (!$issText.Contains('#define AppVersion "1.4.0"')) {
        throw 'R380 pre-1.5.1093 installer version anchor missing'
    }
    [IO.File]::WriteAllText($issPath, $issText.Replace('#define AppVersion "1.4.0"', '#define AppVersion "1.5.1093"'), [Text.UTF8Encoding]::new($false))

    $updaterPath = 'DeskSpace_Windows_R1/DeskSpace/DeskSpaceUpdater.cs'
    $updaterCode = [IO.File]::ReadAllText($updaterPath)
    $beforeVer = 'private static readonly Version InstalledVersion = new(1, 4, 0);'
    if (!$updaterCode.Contains($beforeVer)) {
        throw 'R380 pre-1.5.1093 updater version anchor missing'
    }
    [IO.File]::WriteAllText($updaterPath, $updaterCode.Replace($beforeVer, 'private static readonly Version InstalledVersion = new(1, 5, 1093);'), [Text.UTF8Encoding]::new($false))

    # 8. Apply R201..R231
    foreach ($p in @(
        'r201/apply-r201.ps1', 'r202/apply-r202.ps1', 'r203/apply-r203.ps1', 'r205/apply-r205.ps1',
        'r206/apply-r206.ps1', 'r207/apply-r207.ps1', 'r208/apply-r208.ps1', 'r209/apply-r209.ps1',
        'r210/apply-r210.ps1', 'r211/apply-r211.ps1', 'r212/apply-r212.ps1', 'r214/apply-r214.ps1',
        'r215/apply-r215.ps1', 'r216/apply-r216.ps1', 'r217/apply-r217.ps1', 'r218/apply-r218.ps1',
        'r219/apply-r219.ps1', 'r222/apply-r222.ps1', 'r224/apply-r224.ps1', 'r225/apply-r225.ps1',
        'r226/apply-r226.ps1', 'r227/apply-r227.ps1', 'r228/apply-r228.ps1', 'r229/apply-r229.ps1',
        'r230/apply-r230.ps1', 'r231/apply-r231.ps1'
    )) {
        Invoke-BaselinePatch $p
    }

    # 9. Align legacy test target framework with net8.0-windows10.0.19041.0
    $testProject = 'DeskSpace_Windows_R1/DeskSpace.Tests/DeskSpace.Tests.csproj'
    $tests = [IO.File]::ReadAllText($testProject)
    $targetPattern = '<TargetFramework>net8\.0-windows(?:[0-9.]+)?</TargetFramework>'
    if (([regex]::Matches($tests, $targetPattern)).Count -ne 1) {
        throw 'Cannot align original test target with verified Windows app'
    }
    $tests = [regex]::Replace($tests, $targetPattern, '<TargetFramework>net8.0-windows10.0.19041.0</TargetFramework>')
    [IO.File]::WriteAllText($testProject, $tests, [Text.UTF8Encoding]::new($false))
}
finally {
    if ($hasUiSmoke -and $null -ne $origUiSmokeBytes) {
        [IO.File]::WriteAllBytes([IO.Path]::GetFullPath($uiSmokePath), $origUiSmokeBytes)
    }
    if ($hasPublishR133 -and $null -ne $origPublishR133Bytes) {
        [IO.File]::WriteAllBytes([IO.Path]::GetFullPath($publishR133Path), $origPublishR133Bytes)
    }
    [Environment]::CurrentDirectory = $origCwd
}

Write-Host 'R232 BASELINE PASS: deterministically reconstructed R1..R231 tree from git without external artifacts.'
