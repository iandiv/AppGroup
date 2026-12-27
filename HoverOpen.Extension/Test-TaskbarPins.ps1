#requires -Version 7.4
# Run after an x64 Release build. Loads the matcher from the actual package.
# No UI automation, installation or clicks.
$ErrorActionPreference = 'Stop'
$package = Join-Path $PSScriptRoot 'bin/x64/Release/net8.0-windows10.0.19041.0/HoverOpen.agx'
$zip = [IO.Compression.ZipFile]::OpenRead($package)
try {
    $stream = [IO.MemoryStream]::new()
    $zip.GetEntry('HoverOpen.Extension.dll').Open().CopyTo($stream)
    $assembly = [Reflection.Assembly]::Load($stream.ToArray())
} finally { $zip.Dispose() }

$type = $assembly.GetType('HoverOpen.TaskbarPins', $true)
$checks = 0
function New-TestPins([string]$group) {
    $set = [Activator]::CreateInstance($type)
    $set.Add('group.lnk', 'AppGroup.exe', ('"' + $group + '"'), @($group))
    return $set
}
function Assert-Match($pins, [string]$label, $expected) {
    $actual = $pins.Match($label)
    if ($actual -cne $expected) { throw "[$label] expected [$expected], got [$actual]" }
    $script:checks++
}

$pins = New-TestPins 'Test'
foreach ($label in 'Test', 'TEST pinned', 'test angeheftet', 'Test – 1 aktives Fenster angeheftet',
    'Test – 2 aktive Fenster', 'Test - 1 running window pinned', 'Test: 2 ventanas en ejecución',
    'Test — przypięto', 'Приложение Test закреплено', 'đã ghim Test', 'Test 已固定',
    'Test 固定済み', 'Test 고정됨', 'Test- 2 janelas em execução', 'TestApp (Test)', 'Test_Test') {
    Assert-Match $pins $label 'group.lnk'
}
foreach ($label in '', ' ', 'Testing', 'PreTest', 'Test123', '1Test', 'Test٢', 'Test漢',
    'Test已固定', 'あTest', 'Test고정됨', '𐐀Test', 'Test𐐀', "Test`u{0301}", 'Tes') {
    Assert-Match $pins $label $null
}

Assert-Match (New-TestPins 'Café') "Cafe`u{0301} épinglé" 'group.lnk'
Assert-Match (New-TestPins 'A+B (2)') 'A+B (2) angeheftet' 'group.lnk'
Assert-Match (New-TestPins '工作') '工作 已固定' 'group.lnk'
Assert-Match (New-TestPins '仕事') '仕事 固定済み' 'group.lnk'
Assert-Match (New-TestPins '작업') '작업 고정됨' 'group.lnk'

foreach ($other in 'Test', 'TEST Hub', 'My Test', 'TestPro') {
    $pins = New-TestPins 'Test'
    $pins.Add("$other.lnk", 'Other.exe', '', @('Test'))
    Assert-Match $pins 'Test angeheftet' $null
    Assert-Match $pins "$other pinned" $null
}
$pins = New-TestPins 'Test'
$pins.Add('Hub.lnk', 'Other.exe', '', @('Test'))
Assert-Match $pins 'Test Hub pinned' $null
Assert-Match $pins 'Test angeheftet' 'group.lnk'
$pins.Add('Test 2.lnk', 'APPGROUP.EXE', 'Test 2', @('Test', 'Test 2'))
Assert-Match $pins 'Test 2 pinned' 'Test 2.lnk'   # the longer group name wins
Assert-Match $pins 'Test pinned' 'group.lnk'
$pins.Add('duplicate.lnk', 'AppGroup.exe', 'Test', @('Test'))
Assert-Match $pins 'Test pinned' $null

foreach ($arg in '', '--silent', 'Deleted', '"Test" extra', '"Test', 'Test"') {
    $pins = [Activator]::CreateInstance($type)
    $pins.Add('Test.lnk', 'AppGroup.exe', $arg, @('Test'))
    Assert-Match $pins 'Test pinned' $null
}
$pins = New-TestPins 'Work'
$pins.Add('Work Hub.lnk', 'Other.exe', '', @('Work'))
Assert-Match $pins 'Work Hub angeheftet' $null
Assert-Match $pins 'Work angeheftet' $null
$pins = New-TestPins 'Work Hub'
$pins.Add('Work.lnk', 'Other.exe', '', @('Work Hub'))
Assert-Match $pins 'Work Hub pinned' $null
$pins = [Activator]::CreateInstance($type)
$pins.Add('test.lnk', 'C:\Apps\AppGroup.exe', '"test"', @('Test'))
Assert-Match $pins 'Test angeheftet' 'test.lnk'
$pins = New-TestPins 'Test'
$pins.Add('Test.lnk', '', '', @('Test'))
Assert-Match $pins 'Test angeheftet' $null

function Assert-Scan($pins, [string]$label, [string[][]]$bars, [bool]$expected) {
    $result = $pins.AllowsClick('group.lnk', $label, $bars)
    if ($result -ne $expected) { throw "Scan [$label] expected [$expected], got [$result]" }
    $script:checks++
}

# Store apps may have no shortcut. All these Paint examples use one group
# shortcut and no shortcut at all for the real Paint or Paint 3D.
$paint = New-TestPins 'Paint'
$a = 'Paint angeheftet'
$b = 'Paint 3D angeheftet'
$c = 'Paint – 1 aktives Fenster angeheftet'
Assert-Scan $paint $a (,@($a)) $true
Assert-Scan $paint $a (,@($a, $a)) $false
Assert-Scan $paint $a (,@($a, $b)) $false
Assert-Scan $paint $b (,@($b, $a)) $false
Assert-Scan $paint $a (,@($a, $c)) $false
Assert-Scan $paint $c (,@($c, $a)) $false
Assert-Scan $paint $a (@($a), @($a), @($a)) $true
Assert-Scan $paint $a (@($a), @($a, $b), @($a)) $false
Assert-Scan $paint $a (@($a), @($a), @($a, $a)) $false
Assert-Scan $paint $a (@($a), @($b), @($a)) $false
Assert-Scan $paint $a (@($a), @('Editor'), @('Krita')) $true
Assert-Scan $paint $a (@($a), @(), @($a)) $false
Assert-Scan $paint $a (,@(' ', $a)) $false
Assert-Scan $paint $a @() $false
Assert-Scan $paint $a (,@('Krita')) $false
Assert-Scan $paint $a (,@($b)) $false
Assert-Scan $paint $a (,@($a, 'Paintbrush', 'MyPaint')) $true
Assert-Scan $paint $a (,@($a, '3D PAINT')) $false
Assert-Scan $paint $a (,@($a, 'Приложение Paint закреплено')) $false
Assert-Scan $paint $a (,@($a, 'đã ghim Paint')) $false
Assert-Scan $paint $a (,@($a, 'Paint 已固定')) $false
Assert-Scan $paint $a (,@($a, 'Paint 固定済み')) $false
Assert-Scan $paint $a (,@($a, 'Paint 고정됨')) $false
Assert-Scan $paint $a (,@($a, 'Paint: 2 ventanas en ejecución')) $false
Assert-Scan $paint $a (,@($a, 'Paint — przypięto')) $false
Assert-Scan $paint $a (,@($a, 'Paint- 2 janelas em execução')) $false
Assert-Scan $paint $a (,@($a, 'Paint – 2 aktive Fenster')) $false
$paint.Add('Paint Hub.lnk', 'Other.exe', '', @('Paint'))
Assert-Scan $paint $a (,@($a)) $false
Assert-Scan (New-TestPins 'Test') 'Test angeheftet' (,@('Test Hub', 'Test angeheftet')) $false
Assert-Scan (New-TestPins 'Test') 'Test angeheftet' (,@('Test angeheftet')) $true
# A group whose name is inside another group's name: each label belongs to the longest group that fits.
foreach ($pair in @('test', 'group test'), @('Test', 'group test'), @('TEST', 'Group Test')) {
    $short = $pair[0]; $long = $pair[1]
    $pairs = New-TestPins $short
    $pairs.Add('group test.lnk', 'AppGroup.exe', $long, @($short, $long))
    Assert-Match $pairs "$short pinned" 'group.lnk'
    Assert-Match $pairs "$long pinned" 'group test.lnk'
    Assert-Match $pairs "$long - 1 running window pinned" 'group test.lnk'
    Assert-Scan $pairs "$short pinned" (,@("$short pinned", "$long pinned")) $true
    Assert-Scan $pairs "$short pinned" (@("$short pinned", "$long pinned"), @("$short pinned", "$long pinned")) $true
    Assert-Scan $pairs "$short pinned" (,@("$short pinned", "$short pinned", "$long pinned")) $false
    Assert-Scan $pairs "$short pinned" (,@("$short pinned", "$long pinned", "Notes $short")) $false
}
$pairs = New-TestPins 'ab'
$pairs.Add('cd.lnk', 'AppGroup.exe', 'cd', @('ab', 'cd'))
Assert-Match $pairs 'ab cd pinned' $null   # two different groups of the same length stay ambiguous
Write-Output "$checks checks passed"