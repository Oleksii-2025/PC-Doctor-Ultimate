; PC Doctor Ultimate — сценарий установщика Inno Setup 6.
;
; Сборка (вызывается из build\release.ps1 -BuildInstaller):
;   ISCC.exe /DAppVersion=1.1.0 /DPublishDir=<папка публикации> installer\PcDoctorUltimate.iss
;
; Принципы:
;   * установка для текущего пользователя без прав администратора: %LocalAppData%\Programs\PC Doctor Ultimate;
;   * постоянный AppId — новая версия устанавливается поверх предыдущей;
;   * данные пользователя (%LocalAppData%\PcDoctorUltimate: база, резервные копии, журналы, настройки)
;     и PDF-отчёты установщик не устанавливает, не изменяет и при удалении НЕ удаляет;
;   * перед обновлением и удалением запущенная программа должна быть закрыта (AppMutex).

#ifndef AppVersion
  #define AppVersion "1.1.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\PcDoctorUltimate-" + AppVersion + "-win-x64"
#endif

#define AppName "PC Doctor Ultimate"
#define AppExeName "PcDoctorUltimate.exe"
#define AppPublisher "Oleksii Ovchynnykov"
#define AppUrl "https://github.com/Oleksii-2025/PC-Doctor-Ultimate"
; Совпадает с AppInfo.RunningMutexName в программе.
#define AppMutexName "PcDoctorUltimate.Running"

[Setup]
; Постоянный идентификатор программы — НЕ МЕНЯТЬ: по нему Windows и установщик узнают установленную версию.
AppId={{D6A2FAD4-7168-453B-B24D-4EFC818ADF22}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
AppCopyright=Copyright © 2026 {#AppPublisher}
VersionInfoVersion={#AppVersion}.0
VersionInfoProductVersion={#AppVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Setup
VersionInfoProductName={#AppName}
VersionInfoCopyright=Copyright © 2026 {#AppPublisher}

; Только для текущего пользователя, без запроса прав администратора (UAC).
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DisableDirPage=yes
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
UsePreviousAppDir=yes

; Только 64-разрядная Windows 10/11.
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

; Программа должна быть закрыта перед обновлением и удалением.
AppMutex={#AppMutexName}
CloseApplications=yes
RestartApplications=no

; Оформление.
WizardStyle=modern
SetupIconFile=..\src\PcDoctor.App\Assets\PcDoctorUltimate.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
LicenseFile=..\LICENSE
ShowLanguageDialog=auto

; Результат.
; Папка выпуска своей версии (как у build\release.ps1): установщики разных версий не смешиваются.
OutputDir=..\artifacts\dist\{#AppVersion}
OutputBaseFilename=PcDoctorUltimate-{#AppVersion}-Setup-win-x64
Compression=lzma2/ultra64
SolidCompression=yes
SetupLogging=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"

[CustomMessages]
russian.UserDataKept=Программа удалена.%n%nВаши данные сохранены и не удалялись:%n%1%n(база данных, история проверок, резервные копии, настройки и журналы).%n%nСозданные PDF-отчёты остались в папках, где вы их сохранили.
english.UserDataKept=The program has been removed.%n%nYour data was kept and not deleted:%n%1%n(database, check history, backups, settings and logs).%n%nPDF reports you created remain in the folders where you saved them.
french.UserDataKept=Le programme a été désinstallé.%n%nVos données ont été conservées et n'ont pas été supprimées :%n%1%n(base de données, historique des vérifications, sauvegardes, paramètres et journaux).%n%nLes rapports PDF créés restent dans les dossiers où vous les avez enregistrés.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Только файлы программы из папки публикации. Пользовательские данные сюда не входят.
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

; Раздела [UninstallDelete] нет намеренно: удаляются только файлы, которые установил установщик.
; Папка данных %LocalAppData%\PcDoctorUltimate не удаляется ни при обновлении, ни при удалении.

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent then
    MsgBox(FmtMessage(CustomMessage('UserDataKept'), [ExpandConstant('{localappdata}\PcDoctorUltimate')]), mbInformation, MB_OK);
end;
