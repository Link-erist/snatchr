#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

[Setup]
AppId={{C1CCD26C-C09B-4B7B-A394-978C862379C0}
AppName=Snatchr
AppVersion={#AppVersion}
AppPublisher=Link-erist
AppPublisherURL=https://github.com/Link-erist/snatchr
DefaultDirName={localappdata}\Programs\Snatchr
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\Snatchr.exe
SetupIconFile=..\assets\Snatchr.ico
OutputDir=..\dist
OutputBaseFilename=Snatchr-Setup-win-x64
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern

[Files]
Source: "..\dist\Snatchr\Snatchr.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\Snatchr\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\Snatchr\tools\yt-dlp.exe"; DestDir: "{app}\tools"; Flags: ignoreversion
Source: "..\dist\Snatchr\tools\deno.exe"; DestDir: "{app}\tools"; Flags: ignoreversion
Source: "..\dist\Snatchr\tools\ffmpeg.exe"; DestDir: "{app}\tools"; Flags: ignoreversion
Source: "..\dist\Snatchr\tools\ffprobe.exe"; DestDir: "{app}\tools"; Flags: ignoreversion
Source: "..\dist\Snatchr\tools\*-LICENSE.txt"; DestDir: "{app}\tools"; Flags: ignoreversion
Source: "..\dist\Snatchr\tools\browser-reels.cjs"; DestDir: "{app}\tools"; Flags: ignoreversion
Source: "..\facebook-reels-extension\*"; DestDir: "{app}\facebook-reels-extension"; Flags: ignoreversion
Source: "..\dist\Snatchr\tools\node_modules\playwright-core\*"; DestDir: "{app}\tools\node_modules\playwright-core"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
Type: files; Name: "{app}\tools\facebook-comments.cjs"
Type: files; Name: "{app}\tools\facebook-comments.py"

[Icons]
Name: "{autoprograms}\Snatchr"; Filename: "{app}\Snatchr.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\Snatchr.exe"; Description: "Launch Snatchr"; Flags: postinstall nowait skipifsilent

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunKey, Command: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    RunKey := 'Software\Microsoft\Windows\CurrentVersion\Run';
    if RegQueryStringValue(HKCU, RunKey, 'Snatchr', Command) and
       (CompareText(Command, '"' + ExpandConstant('{app}\Snatchr.exe') + '" --tray') = 0) then
      RegDeleteValue(HKCU, RunKey, 'Snatchr');
  end;
end;
