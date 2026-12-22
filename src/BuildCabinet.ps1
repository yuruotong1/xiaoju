param([string]$OutputPath = "$PSScriptRoot\拾进文件柜.exe",[string]$TestSource,[string]$TestMain)
$ErrorActionPreference = 'Stop'
$base = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$refs = @("/r:$base\WPF\PresentationFramework.dll","/r:$base\WPF\PresentationCore.dll","/r:$base\WPF\WindowsBase.dll","/r:$base\System.Xaml.dll","/r:System.Windows.Forms.dll","/r:System.Drawing.dll","/r:System.IO.Compression.dll","/r:System.Web.Extensions.dll")
$runtime=Get-ChildItem "$env:windir\Microsoft.NET\assembly\GAC_MSIL\System.Runtime" -Recurse -Filter System.Runtime.dll|Select-Object -First 1
$refs += @("/r:$base\System.Runtime.WindowsRuntime.dll","/r:$($runtime.FullName)") + @("Foundation","Storage","Graphics","Media","Globalization").ForEach({"/r:$env:windir\System32\WinMetadata\Windows.$_.winmd"})
$files=@('Cabinet','CabinetPreview','CabinetActivity','WorkJournal','JournalPage','MemoryStore','MemoryWindow','MemoryModel','Routines','RoutineWindow').ForEach({"$PSScriptRoot\$_.cs"})
$files+="$PSScriptRoot\ProjectView.cs"
$files+="$PSScriptRoot\ProjectChat.cs"
$refs+="/resource:$PSScriptRoot\ProjectChat.xaml,ProjectChat.xaml"
$refs+="/resource:$PSScriptRoot\Routines.xaml,Routines.xaml"
$files+=@("$PSScriptRoot\ModelService.cs","$PSScriptRoot\ModelSettings.cs","$PSScriptRoot\AutoMemory.cs","$PSScriptRoot\WorkAssist.cs")
$files+=@("$PSScriptRoot\Corrections.cs","$PSScriptRoot\SheetChanges.cs","$PSScriptRoot\ConversationHelp.cs")
$refs+=@("/r:System.Security.dll","/resource:$PSScriptRoot\ModelSettings.xaml,ModelSettings.xaml")
$options=@('/target:winexe')
if($TestSource){$options=@('/target:exe',"/main:$TestMain");$files+=$TestSource}
& "$base\csc.exe" @refs /nologo /optimize+ @options "/win32icon:$PSScriptRoot\Orange.ico" "/resource:$PSScriptRoot\Cabinet.xaml,Cabinet.xaml" "/resource:$PSScriptRoot\Memory.xaml,Memory.xaml" "/out:$OutputPath" @files
if ($LASTEXITCODE -ne 0) { throw 'Cabinet build failed' }
