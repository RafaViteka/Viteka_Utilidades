$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$version=([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$normal=Join-Path $root 'artifacts/normal-server/Viteka.Server.exe'
$setup=Join-Path $root "artifacts/installer/VitekaUtilidades-Test-Setup-$version-win-x64.exe"
$production=Join-Path $env:ProgramData 'Viteka/UtilidadesAccess'
$review=Join-Path $env:ProgramData 'Viteka/UtilidadesReviewAccess'
foreach($service in @('VitekaUtilidadesAccess','VitekaUtilidadesReviewAccess')){if(Get-Service $service -ErrorAction SilentlyContinue){throw 'Refusing review test over existing services.'}}
foreach($state in @($production,$review)){if(Test-Path $state){throw 'Refusing review test over existing data.'}}
$directory=Join-Path $env:TEMP ('VitekaPcReviewSmoke-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $directory|Out-Null
$install=Join-Path $directory 'Pruebas'
$productionOwned=$false
$normalKey='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{AAC03BF6-8845-4E96-AFC1-73AF54176983}_is1'
$reviewKey='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{8817D5EC-91E7-4C88-88C9-27C66C565B8D}_is1'
if(Test-Path $normalKey){throw 'Refusing test over pre-existing normal installer registration.'}
$registryOwned=$false
function Run([string]$Exe,[string[]]$Arguments,[int]$Seconds=120){
 $process=Start-Process $Exe -ArgumentList $Arguments -PassThru
 if(-not $process.WaitForExit($Seconds*1000)){$process.Kill();throw 'Review test operation timed out.'}
 if($process.ExitCode -ne 0){throw "Review operation failed: $($process.ExitCode)."}
}
function Hash-Private([string]$Path){
 return @(Get-ChildItem (Join-Path $Path 'Private') -File -Recurse|Sort-Object FullName|ForEach-Object { $_.Name+':'+(Get-FileHash $_.FullName -Algorithm SHA256).Hash }) -join '|'
}
function Owned-Clients([string]$Path){
 $expected=[System.IO.Path]::GetFullPath($Path)
 return @(Get-Process -Name Viteka.Desktop -ErrorAction SilentlyContinue|Where-Object {
   try {
     $candidate=$_.Path
     -not [string]::IsNullOrWhiteSpace($candidate) -and [System.IO.Path]::GetFullPath($candidate) -eq $expected
   } catch { $false }
 })
}
try{
 $productionOwned=$true
 Run -Exe $normal -Arguments @('--access-manage','install',('"'+(Join-Path $directory 'NormalClient')+'"'))
 $before=Hash-Private $production
 New-Item $normalKey -Force|Out-Null
 $registryOwned=$true
 New-ItemProperty $normalKey -Name ProductionSmokeMarker -Value 'unchanged'|Out-Null
 New-ItemProperty $normalKey -Name DisplayName -Value 'Viteka normal coexistence fixture'|Out-Null
 Run -Exe $setup -Arguments @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/DIR="'+$install+'"'),('/LOG="'+(Join-Path $directory 'review-install.log')+'"'))
 $info=(Get-Item $setup).VersionInfo
 if($info.ProductName.TrimEnd([char[]]@(32,0)) -ne 'Viteka Utilidades - Pruebas'){throw ('Wrong installer product identity: product=['+$info.ProductName+'] description=['+$info.FileDescription+'] file=['+$setup+']')}
 $productVersion=[Version]::new($info.ProductMajorPart,$info.ProductMinorPart,$info.ProductBuildPart,$info.ProductPrivatePart)
 if($productVersion -ne [Version]"$version.0"){throw "Wrong installer numeric product version: [$productVersion], expected [$version.0]."}
 if(-not(Test-Path $reviewKey) -or (Get-ItemProperty $normalKey).DisplayName -ne 'Viteka normal coexistence fixture'){throw 'Review installer changed normal registration.'}
 $metadata=Get-Content (Join-Path $install 'Cliente/access-server.json') -Raw|ConvertFrom-Json
 if($metadata.ServerUrl -ne 'https://localhost:7448/'){throw 'Review installer did not use its local test endpoint.'}
 $listeners=@(Get-NetTCPConnection -LocalPort 7448 -State Listen)
 if($listeners|Where-Object {$_.LocalAddress -notin @('::1','127.0.0.1')}){throw 'Review service must never listen on the LAN.'}
 if(Get-NetFirewallRule -DisplayName 'VitekaUtilidadesReviewAccess-LAN' -ErrorAction SilentlyContinue){throw 'Review must not add a LAN firewall rule.'}
 $server=Join-Path $install 'Servidor/Viteka.Server.exe'
 Run -Exe $server -Arguments @('--access-health',('"'+(Join-Path $install 'Cliente/access-server.json')+'"'))
 $idHash=(Get-FileHash (Join-Path $review 'Private/review-device.dat') -Algorithm SHA256).Hash
 $env:VITEKA_ACCESS_BOOTSTRAP=Join-Path $install 'Cliente/access-server.json'
 Run -Exe (Join-Path $install 'Cliente/PortalLab/PortalLab.exe') -Arguments @('--check') -Seconds 65
 Run -Exe (Join-Path $install 'Cliente/Viteka.Desktop.exe') -Arguments @('--check-update-notice') -Seconds 30
 Run -Exe (Join-Path $install 'Cliente/Viteka.Desktop.exe') -Arguments @('--check-pause') -Seconds 30
 # Disposable Windows runner only. Create-only, no triggers, inert action.
 $scheduler=New-Object -ComObject Schedule.Service
 $scheduler.Connect()
 $rootFolder=$scheduler.GetFolder('\')
 $fixture=$rootFolder.CreateFolder('Viteka',$null)
 $registered=$false
 try {
   $definition=$scheduler.NewTask(0)
   $definition.RegistrationInfo.Description='Viteka isolated smoke'
   $definition.Settings.AllowDemandStart=$false
   $daily=$definition.Triggers.Create(2)
   $daily.DaysInterval=1
   $daily.StartBoundary=(Get-Date).AddDays(1).ToString('yyyy-MM-ddT02:00:00')
   $execAction=$definition.Actions.Create(0)
   $execAction.Path="$env:SystemRoot\System32\whoami.exe"
   $null=$fixture.RegisterTaskDefinition('Reinicio diario',$definition,2,$null,$null,3,$null)
   $registered=$true
   foreach($mode in @('disable','enable')){
     $entry=$fixture.GetTask('Reinicio diario')
     $material=$entry.Path+'|'+$entry.Enabled.ToString()+'|'+$entry.Xml
     $revision='local-'+[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($material)))
     Run -Exe (Join-Path $install 'Cliente/Viteka.Desktop.exe') -Arguments @('--daily-state',$mode,$revision) -Seconds 30
     if($fixture.GetTask('Reinicio diario').Enabled -ne ($mode -eq 'enable')){throw "Daily state failed: $mode"}
   }
   $fixture.GetTask('Reinicio diario').Enabled=$false
   foreach($choice in @('03:17','24h','48h','72h',(Get-Date).AddDays(7).ToString('yyyy-MM-dd'),'04:23','resume')){
     $entry=$fixture.GetTask('Reinicio diario')
     $material=$entry.Path+'|'+$entry.Enabled.ToString()+'|'+$entry.Xml
     $revision='local-'+[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($material)))
     Run -Exe (Join-Path $install 'Cliente/Viteka.Desktop.exe') -Arguments @('--daily-state','schedule',$revision,$choice) -Seconds 30
     $first=[datetime]$fixture.GetTask('Reinicio diario').Definition.Triggers.Item(1).StartBoundary
     if($choice -eq '03:17' -and ($first.ToString('HH:mm') -ne '03:17' -or $fixture.GetTask('Reinicio diario').Enabled)){throw 'Disabled schedule edit failed'}
     if($choice -in @('24h','48h','72h') -and (!$fixture.GetTask('Reinicio diario').Enabled -or $first -lt (Get-Date).AddHours([int]$choice.Substring(0,2)).AddMinutes(-1))){throw 'Timed resume failed'}
     if($choice -eq '24h' -and $first -lt (Get-Date).AddHours(24).AddMinutes(-1)){throw 'pause too short'}
     if($choice -like '????-??-??' -and $first.ToString('yyyy-MM-dd') -ne $choice){throw 'date mismatch'}
     if($choice -eq '04:23' -and $first.ToString('HH:mm') -ne '04:23'){throw 'time mismatch'}
     if($choice -eq 'resume' -and $first -gt (Get-Date).AddHours(25)){throw 'resume mismatch'}
   }
   $today=(Get-Date).Date
   $days='days='+$today.AddDays(3).ToString('yyyy-MM-dd')+','+$today.AddDays(4).ToString('yyyy-MM-dd')+','+$today.AddDays(7).ToString('yyyy-MM-dd')
   foreach($choice in @($days,'05:14','resume')){
     $entry=$fixture.GetTask('Reinicio diario')
     $material=$entry.Path+'|'+$entry.Enabled.ToString()+'|'+$entry.Xml
     $revision='local-'+[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($material)))
     Run -Exe (Join-Path $install 'Cliente/Viteka.Desktop.exe') -Arguments @('--daily-state','schedule',$revision,$choice) -Seconds 30
     $triggers=$fixture.GetTask('Reinicio diario').Definition.Triggers
     if($choice -eq 'resume'){if($triggers.Count -ne 1){throw 'Calendar reset failed'};continue}
     if($triggers.Count -ne 3){throw 'Unexpected range count'}
     foreach($n in 1..9){
       $day=$today.AddDays($n)
       $hits=0
       foreach($idx in 1..3){
         $part=$triggers.Item($idx)
         if($choice -eq '05:14' -and ([datetime]$part.StartBoundary).ToString('HH:mm') -ne '05:14'){throw 'Time mismatch'}
         if(([datetime]$part.StartBoundary).Date -le $day -and (!$part.EndBoundary -or [datetime]$part.EndBoundary -gt $day)){$hits++}
       }
       if($hits -ne [int]($n -notin @(3,4,7))){throw "Calendar mismatch $n"}
     }
   }
   Write-Output 'PASS: Windows calendar exclusions, intervening dates, time change and reset'
   Write-Output 'PASS: 24h, calendar date, new time and resume'
   Write-Output 'PASS: Windows Task Scheduler disabled and re-enabled inert daily task.'
 } finally {
   if($registered){$fixture.DeleteTask('Reinicio diario',0)}
   $rootFolder.DeleteFolder('Viteka',0)
 }
 $env:VITEKA_UI_SMOKE_REPORT=Join-Path $directory 'review-native.json'
 $env:VITEKA_UI_SMOKE_SCREENSHOT=Join-Path $directory 'review-native.png'
 Run -Exe (Join-Path $install 'Cliente/Viteka.Desktop.exe') -Arguments @('--smoke-ui') -Seconds 100
 $report=Get-Content $env:VITEKA_UI_SMOKE_REPORT -Raw|ConvertFrom-Json
 if(-not $report.passed){throw "Review WebView2 failed: $($report.stage) $($report.error)"}
 $accounts=(Get-FileHash (Join-Path $review 'Private/access.dat') -Algorithm SHA256).Hash
 # Exercise the actual packaged updater -> copied monitor -> installer path.
 Copy-Item (Join-Path $root 'artifacts/update-handoff-check/*') (Join-Path $install 'Cliente') -Recurse -Force
 $updateFolder=Join-Path $directory ('Updates/'+[guid]::NewGuid().ToString('N'))
 New-Item -ItemType Directory $updateFolder -Force|Out-Null
 $updateInstaller=Join-Path $updateFolder 'Viteka-Setup.exe'
 Copy-Item $setup $updateInstaller
 $handoffReport=Join-Path $directory 'handoff-report.json'
 Run -Exe (Get-Command dotnet).Source -Arguments @(('"'+(Join-Path $install 'Cliente/Viteka.Update.Handoff.Checks.dll')+'"'),('"'+$updateInstaller+'"'),('"'+$handoffReport+'"')) -Seconds 130
 $handoff=Get-Content $handoffReport -Raw|ConvertFrom-Json
 if(-not $handoff.passed){throw "Packaged update handoff failed: $($handoff.stage) $($handoff.error)"}
 $monitor=Join-Path $updateFolder 'Monitor/Viteka.Desktop.exe'
 $deadline=(Get-Date).AddMinutes(2)
 $resultPath=Join-Path $updateFolder 'Monitor/result.json'
 while((Get-Date) -lt $deadline){
  if(Test-Path $resultPath){break}
  if(Test-Path (Join-Path $updateFolder 'Monitor/error')){throw 'Monitor reported an installation failure.'}
  Start-Sleep -Seconds 1
 }
 if(-not(Test-Path $resultPath)){throw 'Monitored installer did not finish successfully.'}
 $result=Get-Content $resultPath -Raw|ConvertFrom-Json
 if(-not $result.success -or $result.exitCode -ne 0){throw 'Monitored installer reported a failure.'}
 $logPath=Join-Path $updateFolder 'instalacion.log'
 if(-not(Test-Path $logPath) -or -not(Get-Content $logPath -Raw).Contains('Installation process succeeded.')){throw 'Successful monitor did not match installation log.'}
 $reopenedClient=Join-Path $install 'Cliente/Viteka.Desktop.exe'
 $deadline=(Get-Date).AddSeconds(20)
 while((Get-Date) -lt $deadline -and -not(Owned-Clients -Path $reopenedClient)){Start-Sleep -Seconds 1}
 if(-not(Owned-Clients -Path $reopenedClient)){throw 'The installed application did not reopen after the monitored update.'}
 foreach($path in @($monitor,(Join-Path $install 'Cliente/Viteka.Desktop.exe'))){Owned-Clients -Path $path|Stop-Process -Force}
 Run -Exe $server -Arguments @('--access-health',('"'+(Join-Path $install 'Cliente/access-server.json')+'"'))
 if((Get-FileHash (Join-Path $review 'Private/review-device.dat') -Algorithm SHA256).Hash -ne $idHash){throw 'Review upgrade changed its device identity.'}
 if((Get-FileHash (Join-Path $review 'Private/access.dat') -Algorithm SHA256).Hash -ne $accounts){throw 'Review upgrade changed accounts.'}
 if((Hash-Private $production) -ne $before -or (Get-Service VitekaUtilidadesAccess).Status -ne 'Running'){throw 'Review modified normal installation.'}
 Run -Exe (Join-Path $install 'unins000.exe') -Arguments @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')
 if(Get-Service VitekaUtilidadesReviewAccess -ErrorAction SilentlyContinue){throw 'Review service was not removed.'}
 if(-not(Test-Path $normalKey) -or (Get-ItemProperty $normalKey).ProductionSmokeMarker -ne 'unchanged'){throw 'Review removal damaged normal registration.'}
 if((Hash-Private $production) -ne $before -or (Get-Service VitekaUtilidadesAccess).Status -ne 'Running'){throw 'Review removal affected normal installation.'}
 if((Get-FileHash (Join-Path $review 'Private/review-device.dat') -Algorithm SHA256).Hash -ne $idHash){throw 'Review uninstall lost its identity.'}
 Write-Output 'PASS: isolated installer, local-only service, native WebView2, stable PC ID, upgrade/uninstall and untouched normal service and private data.'
}catch{
 $failure=$_
 Get-Content (Join-Path $directory '*.log') -Tail 12 -ErrorAction SilentlyContinue
 Get-Content (Join-Path $directory 'handoff-report.json') -ErrorAction SilentlyContinue
 $events=Get-WinEvent -FilterHashtable @{LogName='Application';StartTime=(Get-Date).AddMinutes(-4)} -ErrorAction SilentlyContinue|Where-Object {$_.ProviderName -in @('.NET Runtime','Application Error') -and $_.Message.Contains('Viteka.Desktop') }|Select-Object -First 2
 $events.Message
 if($env:VITEKA_UI_SMOKE_REPORT -and (Test-Path $env:VITEKA_UI_SMOKE_REPORT)){Get-Content $env:VITEKA_UI_SMOKE_REPORT}
 Write-Output ('Review failure: '+$failure.Exception.Message)
 throw $failure
}finally{
 $uninstall=Join-Path $install 'unins000.exe'
 if((Test-Path $uninstall) -and (Get-Service VitekaUtilidadesReviewAccess -ErrorAction SilentlyContinue)){Run -Exe $uninstall -Arguments @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')}
 if($productionOwned){Run -Exe $normal -Arguments @('--access-manage','uninstall')}
 if($registryOwned -and (Test-Path $normalKey)){Remove-Item $normalKey -Recurse -Force}
 foreach($state in @($production,$review)){if(Test-Path $state){Remove-Item $state -Recurse -Force}}
}
