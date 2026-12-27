# Set Working Directory
Split-Path $MyInvocation.MyCommand.Path | Push-Location
[Environment]::CurrentDirectory = $PWD

Remove-Item "$env:RELOADEDIIMODS/p3ppc.progressiveAnalyze/*" -Force -Recurse
dotnet publish "./p3ppc.progressiveAnalyze.csproj" -c Release -o "$env:RELOADEDIIMODS/p3ppc.progressiveAnalyze" /p:OutputPath="./bin/Release" /p:ReloadedILLink="true"

# Restore Working Directory
Pop-Location