#define At "@"
{ 执行脚本和程序、写受保护的文件。 }

type
  TToolResult = record
    Ok: Boolean;
    ExitCode: Integer;
    Json, Text, LogFile: String;
  end;

  TSecurityAttributes = record
    Length: Cardinal;
    Descriptor: Cardinal;
    Inherit: LongInt;
  end;

const
  { 只有 SYSTEM 和 Administrators 能读写，不继承上级目录的权限。 }
  ProtectedSddl = 'O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)';

function SddlToDescriptor(Sddl: String; Revision: Cardinal; var Descriptor: Cardinal; var Size: Cardinal): LongInt;
  external 'ConvertStringSecurityDescriptorToSecurityDescriptorW{#At}advapi32.dll stdcall setuponly';
function CreateFile(Name: String; Access, Share: Cardinal; var Security: TSecurityAttributes; Disposition, Flags: Cardinal; Template: LongInt): LongInt;
  external 'CreateFileW{#At}kernel32.dll stdcall setuponly';
function CloseHandle(Handle: LongInt): LongInt;
  external 'CloseHandle{#At}kernel32.dll stdcall setuponly';
{ Value 为 0 时删除这个环境变量。安装和卸载都用。 }
function ClearVariable(Name: String; Value: LongInt): Boolean;
  external 'SetEnvironmentVariableW{#At}kernel32.dll stdcall';
function LocalFree(Memory: Cardinal): Cardinal;
  external 'LocalFree{#At}kernel32.dll stdcall setuponly';

{ 新建文件并写入一行。权限在建文件时就定好，中间没有别人能读的时刻。文件已存在时失败。 }
procedure WriteProtected(const Path, Text: String);
var
  Security: TSecurityAttributes;
  Size: Cardinal;
  Handle: LongInt;
begin
  if SddlToDescriptor(ProtectedSddl, 1, Security.Descriptor, Size) = 0 then RaiseException('无法设置文件权限：' + Path);
  Security.Length := 12;
  Security.Inherit := 0;
  { GENERIC_WRITE，不共享，CREATE_NEW。 }
  Handle := CreateFile(Path, $40000000, 0, Security, 1, $80, 0);
  LocalFree(Security.Descriptor);
  if Handle = -1 then RaiseException('无法新建文件（可能已存在）：' + Path);
  CloseHandle(Handle);
  if not SaveStringToFile(Path, UTF8Encode(Text + #13#10), True) then RaiseException('无法写入文件：' + Path);
end;

{ 参数值里不能有引号和控制字符；开头的连字符会被 PowerShell 当成参数名。 }
function BadValue(const Value: String): Boolean;
var
  I: Integer;
begin
  Result := Copy(Value, 1, 1) = '-';
  for I := 1 to Length(Value) do
    if (Value[I] < ' ') or (Value[I] = '"') then Result := True;
end;

{ 一个脚本参数。值为空时不给这个参数。 }
function Arg(const Name, Value: String): String;
var
  Text: String;
begin
  Result := '';
  if Value = '' then Exit;
  if BadValue(Value) then RaiseException('设置中含有不能使用的字符：' + Value);
  Text := Value;
  if Text[Length(Text)] = '\' then Text := Text + '\';
  Result := ' -' + Name + ' "' + Text + '"';
end;

function PolicyBlocksScripts: Boolean;
var
  Policy: String;
  Enabled: Cardinal;
  Key: String;
begin
  Key := 'Software\Policies\Microsoft\Windows\PowerShell';
  Result := False;
  if not RegQueryStringValue(HKLM, Key, 'ExecutionPolicy', Policy) then
    if not RegQueryStringValue(HKCU, Key, 'ExecutionPolicy', Policy) then Policy := '';
  if (CompareText(Policy, 'AllSigned') = 0) or (CompareText(Policy, 'Restricted') = 0) then Result := True;
  if RegQueryDWordValue(HKLM, Key, 'EnableScripts', Enabled) and (Enabled = 0) then Result := True;
end;

{ 最后一个非空行。脚本约定这一行是 JSON 对象；其余行记入安装日志，按 UTF-8 解不开的除外：PowerShell 脚本的文字在它自己的日志里。 }
function TakeJson(const Lines: TArrayOfString): String;
var
  I, Last: Integer;
begin
  Result := '';
  Last := GetArrayLength(Lines) - 1;
  while (Last >= 0) and (TrimText(Lines[Last]) = '') do Last := Last - 1;
  for I := 0 to GetArrayLength(Lines) - 1 do begin
    if (I = Last) and (Copy(TrimText(Lines[I]), 1, 1) = '{') then Result := TrimText(Lines[I])
    { 结果行可能带新建的密钥，任何以 JSON 开头的行都不进日志。 }
    else if (TrimText(Lines[I]) <> '') and (Copy(TrimText(Lines[I]), 1, 1) <> '{') and (Pos(#$FFFD, Lines[I]) = 0) then Log('  ' + Lines[I]);
  end;
end;

procedure ReadToolJson(var R: TToolResult);
begin
  R.Ok := JsonTrue(R.Json, 'ok');
  R.LogFile := JsonText(R.Json, 'log');
  R.Text := JsonText(R.Json, 'error.message');
  if R.Text = '' then R.Text := JsonText(R.Json, 'message');
  if R.Ok or (R.Text <> '') then Exit;
  if R.Json <> '' then
    R.Text := Format('结果为未通过（退出码 %d）。', [R.ExitCode])
  else if PolicyBlocksScripts then
    R.Text := '计算机策略禁止运行 PowerShell 脚本。请联系管理员调整组策略“启用脚本执行”后重试。'
  else
    R.Text := Format('命令没有返回结果（退出码 %d），详情见安装日志。', [R.ExitCode]);
end;

{ Name 只用于日志和界面图片的示例数据。参数里不得有口令和密钥。 }
function RunTool(const Name, FileName, Params: String): TToolResult;
var
  Output: TExecOutput;
  Started: Boolean;
begin
  Log('执行 ' + Name + '：' + FileName + ' ' + Params);
#ifdef Preview
  Result.Json := PreviewJson(Name);
  Result.ExitCode := StrToIntDef(JsonText(Result.Json, 'exit'), 0);
#else
  { 从 PowerShell 7 启动安装程序时，它的模块路径会传下来，系统自带的 5.1 加载不了那些模块。 }
  ClearVariable('PSModulePath', 0);
  try
    { 工作目录不能留空：缺省是程序所在目录，而 Sysnative 目录对 64 位的 PowerShell 不存在，它编译模块时会失败。 }
    Started := ExecAndCaptureOutput(FileName, Params, ExpandConstant('{tmp}'), SW_SHOWNORMAL, ewWaitUntilTerminated, Result.ExitCode, Output);
  except
    Log(GetExceptionMessage);
    Started := False;
  end;
  if Started then begin
    Result.Json := TakeJson(Output.StdOut);
    TakeJson(Output.StdErr);
  end else
    Result.ExitCode := -1;
#endif
  ReadToolJson(Result);
  if Result.LogFile <> '' then Log('  日志：' + Result.LogFile);
  if Result.Ok then Log(Format('%s 完成，退出码 %d', [Name, Result.ExitCode]))
  else Log(Format('%s 未完成，退出码 %d：%s', [Name, Result.ExitCode, Result.Text]));
end;

{ 临时目录里的随机文件名。 }
function NewTempName: String;
begin
  repeat
    Result := ExpandConstant('{tmp}\') + 'p' + IntToStr(Random(1000000000)) + '.tmp';
  until not FileExists(Result);
end;

procedure ExtractScript(const Name: String);
begin
#ifndef Preview
  ExtractTemporaryFile(Name);
#endif
end;

{ 始终用 64 位的 Windows PowerShell。 }
function RunScriptFile(const Script, Params: String): TToolResult;
begin
  Result := RunTool(ChangeFileExt(ExtractFileName(Script), ''),
    ExpandConstant('{sysnative}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + Script + '"' + Params + ' -Json');
end;

{ Script 为程序目录下的相对路径。 }
function RunScript(const Script, Params: String): TToolResult;
begin
  Result := RunScriptFile(ExpandConstant('{app}\') + Script, Params);
end;
