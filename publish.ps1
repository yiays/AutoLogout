Param (
  [string]$version,
  [string]$urls
)

wingetcreate update Yiays.AutoLogout `
  --version $version `
  --urls $urls `
  --submit