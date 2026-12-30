; Propeton Next - professional installer (Inno Setup 6).
; Build:  powershell -File scripts\Build-Installer.ps1
; Output: INSTALLEREND\PropetonNext-Setup-<ver>.exe
; User data in %LOCALAPPDATA%\PropetonNext is NEVER created, modified or deleted by this installer.
#define MyAppName "Propeton Next"
#ifndef MyAppVersion
  #error Build with scripts\Build-Installer.ps1 (it passes MyAppVersion and SrcDir)
#endif
#ifndef SrcDir
  #error Build with scripts\Build-Installer.ps1 (it passes MyAppVersion and SrcDir)
#endif
#define MyAppExeName "Propeton.Next.exe"
; كلمة سر التثبيت: تُطلب عند تشغيل ملف التثبيت (الملفات مشفّرة بها). لا تُكتب هنا: تُقرأ من secrets\installer_password.txt (سطر واحد، خارج Git).
#define PwHandle FileOpen(SourcePath + "..\secrets\installer_password.txt")
#define MyInstallerPassword Trim(FileRead(PwHandle))
#expr FileClose(PwHandle)
#if MyInstallerPassword == ""
  #error secrets\installer_password.txt is missing or empty
#endif
[Setup]
AppId={{18B69617-74B8-4E24-8DE5-7DC0A65FD510}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher=Propeton
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductName={#MyAppName}
VersionInfoDescription=Propeton Next Setup
DefaultDirName={autopf}\Propeton Next
DefaultGroupName=Propeton Next
DisableProgramGroupPage=yes
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=..\src\Propeton.Desktop\Assets\propeton.ico
InfoBeforeFile=InfoBefore_AR.txt
OutputDir=..\INSTALLEREND
OutputBaseFilename=PropetonNext-Setup-{#MyAppVersion}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
PrivilegesRequired=admin
Password={#MyInstallerPassword}
Encryption=yes
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
[Languages]
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"
[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
[Files]
Source: "{#SrcDir}\Propeton.Next.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\CONNECTION_GUIDE_AR.md"; DestDir: "{app}\docs"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\docs\PRODUCTION_READINESS_AR.md"; DestDir: "{app}\docs"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\docs\FAT_SAT_ACCEPTANCE_AR.md"; DestDir: "{app}\docs"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\docs\RECIPE_FIELDS_AND_TECH_REFERENCES_AR.md"; DestDir: "{app}\docs"; Flags: ignoreversion skipifsourcedoesntexist
[Icons]
Name: "{autoprograms}\Propeton Next"; Filename: "{app}\{#MyAppExeName}"
Name: "{autoprograms}\Propeton Next - الوثائق"; Filename: "{app}\docs"
Name: "{autodesktop}\Propeton Next"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent; Check: FileExists(ExpandConstant('{app}\{#MyAppExeName}'))
; NOTE: no [UninstallDelete] on purpose - the database/settings are kept on uninstall.








