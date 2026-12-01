; Experimental side-by-side installer. Does not launch Qiqqa or touch library directories.
#ifndef AppSource
  #error AppSource must point to a complete validated build staging folder
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif
[Setup]
AppId={{49EC52C7-128D-49A8-BB92-BB1AB375F302}
AppName=Qiqqa Research Intelligence (Preview)
AppVersion=0.1.0
DefaultDirName={localappdata}\Programs\QiqqaResearchPreview
DefaultGroupName=Qiqqa Research Preview
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
MinVersion=10.0
LicenseFile=..\..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=QiqqaResearchIntelligence-preview
Compression=lzma2
SolidCompression=yes
UninstallDisplayIcon={app}\Qiqqa.exe

[Files]
Source: "{#AppSource}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Qiqqa Research Preview"; Filename: "{app}\Qiqqa.exe"

[Code]
function InitializeSetup(): Boolean;
var
  ReleaseValue: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', ReleaseValue) and (ReleaseValue >= 528040);
  if not Result then
    MsgBox('Microsoft .NET Framework 4.8 or later is required.', mbError, MB_OK);
end;
