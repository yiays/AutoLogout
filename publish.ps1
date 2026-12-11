Param (
  [string]$version,
  [Parameter(ValueFromRemainingArguments = $true)]
  [string]$urls
)

$joined_urls = $urls -join " "

wingetcreate update Yiays.AutoLogout `
  --version $version `
  --urls $joined_urls `
  --submit