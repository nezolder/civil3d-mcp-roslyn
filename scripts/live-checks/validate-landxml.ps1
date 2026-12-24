# Checks LandXML files against the official LandXML-1.2.xsd that Autodesk products install.
# It only reads; the schema is not part of this repository.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts/live-checks/validate-landxml.ps1 -Schema <LandXML-1.2.xsd> -Folder <folder with .xml files>
#
# One line per file, then its different messages with their count and first line. Exit code 1 when a file has an error.
param([Parameter(Mandatory)][string]$Schema, [Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
$schemas = New-Object System.Xml.Schema.XmlSchemaSet
[void]$schemas.Add([NullString]::Value, (Resolve-Path -LiteralPath $Schema).ProviderPath)
$schemas.Compile()
$target = @($schemas.Schemas())[0]
Write-Output "SCHEMA $([IO.Path]::GetFileName($Schema)): namespace $($target.TargetNamespace), version $($target.Version), $($schemas.GlobalElements.Count) elements"
$failed = 0
foreach ($file in Get-ChildItem -LiteralPath $Folder -Filter *.xml | Sort-Object Name) {
  $settings = New-Object System.Xml.XmlReaderSettings
  $settings.ValidationType = [System.Xml.ValidationType]::Schema
  # An element that the schema does not know is only a warning in .NET, so warnings count too.
  $settings.ValidationFlags = $settings.ValidationFlags -bor [System.Xml.Schema.XmlSchemaValidationFlags]::ReportValidationWarnings
  $settings.Schemas = $schemas
  $messages = @{}
  $count = 0
  $elements = 0
  $settings.add_ValidationEventHandler({
    param($sender, $e)
    $script:count++
    $text = "$($e.Severity): $($e.Message)"
    if ($script:messages.ContainsKey($text)) { $script:messages[$text].Count++ } else { $script:messages[$text] = [pscustomobject]@{ Count = 1; Line = $e.Exception.LineNumber } }
  })
  $reader = [System.Xml.XmlReader]::Create($file.FullName, $settings)
  try {
    while ($reader.Read()) { if ($reader.NodeType -eq [System.Xml.XmlNodeType]::Element) { $elements++ } }
  } catch { $count++; $messages["Unreadable: $($_.Exception.Message)"] = [pscustomobject]@{ Count = 1; Line = 0 } } finally { $reader.Dispose() }
  Write-Output "$(if ($count) { 'FAIL' } else { 'PASS' }) $($file.Name): $elements elements, $($file.Length) bytes, $count messages"
  if ($count) { $failed++ }
  $messages.GetEnumerator() | Sort-Object { $_.Value.Line } | Select-Object -First 25 | ForEach-Object { Write-Output "  $($_.Value.Count) x, first at line $($_.Value.Line): $($_.Key)" }
}
exit [int]($failed -gt 0)
