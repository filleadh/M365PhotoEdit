param(
    [string]$Executable = (Join-Path $PSScriptRoot '..\artifacts\win-x64\M365PhotoEdit.App.exe')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class SmokeTestWindows
{
    private delegate bool EnumWindowsCallback(IntPtr handle, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int maxCount);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);

    public static IntPtr Find(uint processId, string title)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((handle, state) =>
        {
            GetWindowThreadProcessId(handle, out uint owner);
            var text = new StringBuilder(512);
            GetWindowText(handle, text, text.Capacity);
            if (owner == processId && IsWindowVisible(handle) && text.ToString() == title)
            {
                found = handle;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
'@
$process = Start-Process -FilePath (Resolve-Path $Executable).Path -PassThru
try {
    if (-not $process.WaitForInputIdle(30000)) { throw 'Application did not become idle.' }
    Start-Sleep -Seconds 2
    $process.Refresh()
    if ($process.HasExited) { throw 'Application exited during startup.' }
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    if ($null -eq $window) { throw 'Application window not found.' }

    function Find-Element([string]$Name) {
        $condition = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty, $Name)
        $element = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($null -eq $element) { throw "Missing UI element: $Name" }
        return $element
    }

    Write-Output "Window: $($window.Current.Name)"
    foreach ($name in @('Connection', 'One user', 'Bulk update', 'Activity', 'Tenant ID', 'Client ID',
            'Sign in and check access')) {
        $null = Find-Element $name
        Write-Output "Verified UI element: $name"
    }
    $tabContent = @{
        'One user'    = @('Upload photo...', 'Back up existing photo')
        'Bulk update' = @('Upload ready photos...', 'Back up existing photos')
        'Activity'    = @('Activity log')
        'About'       = @('Author: Robert Kearney', 'Setup instructions', 'MIT License')
        'Connection'  = @()
    }
    foreach ($tab in @('One user', 'Bulk update', 'Activity', 'About', 'Connection')) {
        $element = Find-Element $tab
        $pattern = $element.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
        $pattern.Select()
        Start-Sleep -Milliseconds 300
        if (-not $pattern.Current.IsSelected) { throw "Tab failed: $tab" }
        Write-Output "Navigated tab: $tab"
        foreach ($name in $tabContent[$tab]) {
            $found = Find-Element $name
            if ($name -like 'Back up*') {
                $toggle = $found.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
                if ($toggle.Current.ToggleState -ne 'On') { throw "Not selected by default: $name" }
            }
            Write-Output "Verified: $name"
        }
        if ($tab -eq 'About') {
            (Find-Element 'MIT License').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            $licenseHandle = [IntPtr]::Zero
            for ($i = 0; $i -lt 20 -and $licenseHandle -eq [IntPtr]::Zero; $i++) {
                Start-Sleep -Milliseconds 100
                $licenseHandle = [SmokeTestWindows]::Find($process.Id, 'MIT License')
            }
            if ($licenseHandle -eq [IntPtr]::Zero) { throw 'License window did not open.' }
            $licenseWindow = [System.Windows.Automation.AutomationElement]::FromHandle($licenseHandle)
            try {
                $textBox = $licenseWindow.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
                    [System.Windows.Automation.PropertyCondition]::new(
                        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                        [System.Windows.Automation.ControlType]::Edit))
                if ($null -eq $textBox) { throw 'License text not found.' }
                $licenseText = $textBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
                $expectedLicense = Get-Content (Join-Path $PSScriptRoot '..\LICENSE') -Raw
                if (($licenseText -replace "`r`n", "`n") -ne ($expectedLicense -replace "`r`n", "`n")) {
                    throw 'Displayed license does not match the project LICENSE.'
                }
                Write-Output 'Verified full project license.'
            }
            finally {
                $licenseWindow.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
            }
        }
    }

    foreach ($name in @('Tenant ID', 'Client ID')) {
        $element = Find-Element $name
        $element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('not-a-guid')
    }
    $button = Find-Element 'Sign in and check access'
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Seconds 1
    $elements = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)
    $validationText = $elements | Where-Object {
        $_.Current.Name -like '*valid, nonempty tenant*'
    } | Select-Object -First 1
    if ($null -eq $validationText) { throw 'Expected invalid configuration error was not displayed.' }
    Write-Output "Validation displayed: $($validationText.Current.Name)"
    Write-Output 'Published executable startup, tab navigation, and configuration validation passed.'
}
finally {
    $process.Refresh()
    if (-not $process.HasExited) { Stop-Process -Id $process.Id }
}
