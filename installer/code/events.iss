{ Inno Setup 的事件入口。 }

function InitializeSetup: Boolean;
begin
  Result := False;
  try
    LoadAnswers;
    CheckAnswerNames;
    CheckServiceName(Param('SERVICE', DefaultService));
    if WizardSilent and (Param('KEYNAME', '') <> '') and (Param('KEYOUTFILE', '') = '') then
      RaiseException('无人值守安装创建密钥时，须使用 KEYOUTFILE 指定保存密钥的文件。');
    if FileExists(Param('KEYOUTFILE', '')) then
      RaiseException('KEYOUTFILE 指定的文件已存在：' + Param('KEYOUTFILE', ''));
    Result := True;
  except
    ErrorBox(GetExceptionMessage);
  end;
end;

procedure InitializeWizard;
#ifdef Preview
var
  Ignored: String;
#endif
begin
  LoadOptions;
  BuildPages;
  BuildValidatePage;
#ifdef Preview
  StartPreview;
  if ExpandConstant('{param:DIALOG}') = 'license' then ShowLicense(nil);
  if ExpandConstant('{param:DIALOG}') = 'password' then AskExportPassword(Ignored);
  if ExpandConstant('{param:DIALOG}') = 'problems' then begin
    RunProbe;
    ShowProblems(nil);
  end;
#endif
end;

function UpdateOnly: Boolean;
begin
  Result := Installed and UpdateRadio.Checked and (HasBridge or HasApi or HasEvents);
end;

{ 无人值守时不经过页面，全部检查在 PrepareToInstall 里完成。 }
function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if PageID = ModePage.ID then Result := not Installed or not (HasBridge or HasApi or HasEvents)
  else if PageID = wpSelectComponents then Result := UpdateOnly
  else if PageID = RemotePage.ID then Result := not RemoteBridge
  else if PageID = U8Page.ID then Result := not NeedAccounts
  else if PageID = AccessPage.ID then Result := not NewApi and (not NewBridge or ApiSelected or HasApi)
  else if PageID = KeyPage.ID then Result := not NewApi
  else if PageID = EventsPage.ID then Result := not NewEvents;
  if WizardSilent and (PageID <> wpReady) then Result := True;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if WizardSilent then Exit;
  if CurPageID = CheckPage.ID then FillChecks
  else if CurPageID = RemotePage.ID then ShowRemotePage
  else if CurPageID = EventsPage.ID then ShowEventsPage
  else if CurPageID = U8Page.ID then BuildU8Page
  else if CurPageID = AccessPage.ID then BuildAccessPage
  else if CurPageID = wpFinished then ShowResult;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if WizardSilent then Exit;
  if CurPageID = wpWelcome then begin
    Result := ProbeWithProgress;
    if Result then RefreshComponents;
  end
  else if CurPageID = wpSelectComponents then Result := ErrorBox(CheckComponents)
  else if CurPageID = CheckPage.ID then Result := LeaveCheckPage and ConfirmLocalClient
  else if CurPageID = RemotePage.ID then Result := ValidateAfter(LeaveRemotePage, UptoRemote)
  else if CurPageID = U8Page.ID then Result := ValidateAfter(LeaveU8Page, UptoAccounts)
  else if CurPageID = AccessPage.ID then Result := ValidateAfter(LeaveAccessPage, UptoAccess)
  else if CurPageID = KeyPage.ID then Result := ValidateAfter(LeaveKeyPage, UptoKey)
  else if CurPageID = EventsPage.ID then Result := ValidateAfter(LeaveEventsPage, UptoEvents) and ConfirmLogins;
end;

{ 返回上一页时保留已填写的操作员和口令。 }
function BackButtonClick(CurPageID: Integer): Boolean;
begin
  if CurPageID = EventsPage.ID then StorePushRows;
  Result := True;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := SummaryText(Space, NewLine) + NewLine + '安装目录' + NewLine + Space + WizardDirValue;
end;

{ 无人值守安装的全部检查。返回说明文字时安装不开始，退出码 7。 }
function CheckSilent: String;
begin
  Result := RunProbe;
  if Result <> '' then Exit;
  ApplyProbe;
  Result := CheckComponents;
  if Result = '' then if not ChecksFailed(Result) then Result := '';
  if Result = '' then Result := CheckValues;
  if Result = '' then Result := CheckRemoteOptions;
  if Result = '' then Result := CheckU8Options;
  if Result = '' then Result := CheckAccessOptions;
  if Result = '' then Result := CheckKeyOptions;
  if Result = '' then Result := CheckEventsOptions;
  if Result = '' then Result := SettingsProblem(UptoEvents);
  if (Result = '') and LocalClientMissing and not Opt.AllowLocal then
    Result := 'U8 连接服务不允许本机访问。指定 ALLOWLOCAL=1 表示同意将本机加入允许访问的计算机，并重新启动 U8 连接服务。';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not WizardSilent then Exit;
  try
    Result := CheckSilent;
  except
    Result := GetExceptionMessage;
  end;
  if Result <> '' then Log('不能安装：' + Result);
end;

function Flag(Value: Boolean): String;
begin
  if Value then Result := '1' else Result := '';
end;

procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  SaveOptions(PreviousDataKey);
  SetPreviousData(PreviousDataKey, 'Title', GetDisplayName(''));
  SetPreviousData(PreviousDataKey, 'Bridge', Flag(BridgeSelected or (GetPreviousData('Bridge', '') = '1')));
  SetPreviousData(PreviousDataKey, 'Api', Flag(ApiSelected or (GetPreviousData('Api', '') = '1')));
  SetPreviousData(PreviousDataKey, 'Events', Flag(EventsSelected or (GetPreviousData('Events', '') = '1')));
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then RunSteps;
end;

function GetCustomSetupExitCode: Integer;
begin
  Result := StepsExitCode;
end;
