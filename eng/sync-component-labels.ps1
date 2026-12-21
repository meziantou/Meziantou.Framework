<#
.SYNOPSIS
Creates the component:* labels of eng/component-labels.json that the GitHub repository does not have.

.DESCRIPTION
The workflow .github/workflows/sync-component-labels.yml runs it when the list changes on the main branch. A component:*
label of the repository that is not in the list is reported as a warning and never deleted: its issues have to be moved
to another label first.
#>
param(
    # The GitHub repository, for instance meziantou/Meziantou.Framework
    [Parameter(Mandatory)]
    [string]$Repository,

    # Writes the labels that would be created, without creating them
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

$components = @((Get-Content -LiteralPath (Join-Path $PSScriptRoot 'component-labels.json') -Raw | ConvertFrom-Json).name)
$existingLabels = @(gh api "repos/$Repository/labels?per_page=100" --paginate --jq '.[].name')
if ($LASTEXITCODE -ne 0) {
    throw "Listing the labels of $Repository failed with exit code $LASTEXITCODE"
}

$created = 0
foreach ($component in $components) {
    # GitHub compares the names of the labels without case
    $label = "component:$component"
    if ($label -in $existingLabels) {
        continue
    }

    $created++
    if ($DryRun) {
        Write-Host "${label}: would be created"
        continue
    }

    gh label create $label --repo $Repository --color 1D76DB --description "Issues related to the $component component"
    if ($LASTEXITCODE -ne 0) {
        throw "Creating the label $label failed with exit code $LASTEXITCODE"
    }

    Write-Host "${label}: created"
}

$unknownLabels = @($existingLabels | Where-Object { $_ -like 'component:*' -and $_.Substring('component:'.Length) -notin $components })
foreach ($label in $unknownLabels) {
    Write-Host "::warning::The label $label is not in eng/component-labels.json"
}

Write-Host "$($components.Count) component(s): $created missing label(s), $($unknownLabels.Count) unknown label(s)"
