# C12 demo target. Run with Windows PowerShell in STA mode.
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

$groups = (whoami /groups /fo csv /nh) -join [Environment]::NewLine
$integrity = [regex]::Match($groups, 'S-1-16-[0-9]+').Value
if (-not $integrity) { throw 'Integrity SID could not be read.' }

$script:clicks = 0
$window = New-Object System.Windows.Forms.Form
$window.StartPosition = 'CenterScreen'
$window.ClientSize = [Drawing.Size]::new(510, 240)
$heading = New-Object System.Windows.Forms.Label
$heading.Text = "Draw in this window. In cursor mode, click the button below."
$heading.SetBounds(24, 25, 460, 35)
$heading.Font = [Drawing.Font]::new('Segoe UI', 10)
$button = New-Object System.Windows.Forms.Button
$button.Text = 'Count physical click'
$button.SetBounds(24, 175, 200, 36)
$title = "C12 target | PID $PID | $integrity"
$window.Text = "$title | clicks=0"
$button.Add_Click({
    $script:clicks++
    $window.Text = "$title | clicks=$script:clicks"
})
$window.Controls.Add($heading)
$window.Controls.Add($button)
try { [System.Windows.Forms.Application]::Run($window) }
finally { $window.Dispose() }
