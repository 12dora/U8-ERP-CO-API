; 安装程序纯逻辑的测试：JSON 读取、应答文件、名单、参数引号。由 logic.sh 在 Wine 上运行，结果写到 /OUT 指定的文件。
#define AppTitle "U8 ERP CO API"
#define ManagerTitle "U8 接口管理工具"

[Setup]
AppId=u8co-installer-logic-test
AppName=logic-test
AppVersion=0.0.1
DefaultDirName={tmp}
Uninstallable=no
OutputBaseFilename=logic-test

[Languages]
Name: "zh"; MessagesFile: "..\ChineseSimplified.isl"

[Code]
#include "..\code\json.iss"
#include "..\code\options.iss"
#include "..\code\tools.iss"

var
  Report: TArrayOfString;

procedure Equal(const Name, Actual, Expected: String);
var
  Count: Integer;
begin
  Count := GetArrayLength(Report);
  SetArrayLength(Report, Count + 1);
  if Actual = Expected then Report[Count] := 'OK ' + Name
  else Report[Count] := 'FAIL ' + Name + '：[' + Actual + ']，应为 [' + Expected + ']';
end;

function Refused(const Value: String): String;
begin
  Result := 'no';
  try
    Arg('Name', Value);
  except
    Result := 'yes';
  end;
end;

procedure TestJson;
var
  S: String;
begin
  S := '{"ok":true,"a":"\u4e2d\u6587\\\"x\"","n":null,"num":18089,"list":["801", "802"],"o":{"m":"直接写的中文","e":[]},"last":"}],"}';
  Equal('布尔', JsonRaw(S, 'ok'), 'true');
  Equal('转义', JsonText(S, 'a'), '中文\"x"');
  Equal('空值', JsonText(S, 'n'), '');
  Equal('数字', JsonText(S, 'num'), '18089');
  Equal('数组', JsonText(S, 'list.1'), '802');
  Equal('数组越界', JsonText(S, 'list.2'), '');
  Equal('嵌套', JsonText(S, 'o.m'), '直接写的中文');
  Equal('空数组', JsonText(S, 'o.e.0'), '');
  Equal('字符串里的括号', JsonText(S, 'last'), '}],');
  Equal('没有的键', JsonText(S, 'none.x'), '');
  Equal('不是 JSON', JsonText('错误', 'ok'), '');
  Equal('带空白', JsonText('{ "a" : [ { "b" : "1" } , { "b" : "2" } ] }', 'a.1.b'), '2');
end;

procedure TestOptions;
begin
  Equal('名单整理', CommaList(' 801， 802;803、,801 '), '801,802,803,801');
  Equal('名单为空', CommaList(' , '), '');
  Equal('名单差', ListWithout('801,802,803', '802'), '801,803');
  Equal('名单全去掉', ListWithout('801', '801'), '');
  Equal('只按整项比较', ListWithout('801,8011', '801'), '8011');
  Equal('命令行优先', Param('U8SERVER', ''), 'FROMCMD');
  Equal('应答文件', Param('KEYNAME', ''), '示例=名称');
  Equal('缺省值', Param('PFX', 'none'), 'none');
  Equal('缺省服务的 AppId', GetAppId(''), 'U8-ERP-CO-API');
end;

procedure TestTools;
var
  Path: String;
  Text: AnsiString;
begin
  Equal('参数', Arg('Root', 'C:\Program Files\接口'), ' -Root "C:\Program Files\接口"');
  Equal('末尾反斜杠', Arg('Root', 'C:\a\'), ' -Root "C:\a\\"');
  Equal('空参数', Arg('Root', ''), '');
  Equal('拒绝引号', Refused('a" -Json "'), 'yes');
  Equal('拒绝开头连字符', Refused('-Json'), 'yes');
  Path := NewTempName;
  WriteProtected(Path, '口令1');
  LoadStringFromFile(Path, Text);
  Equal('受保护的文件', UTF8Decode(Text), '口令1' + #13#10);
end;

function InitializeSetup: Boolean;
begin
  Result := False;
  try
    TestJson;
    TestOptions;
    TestTools;
  except
    Equal('意外错误', GetExceptionMessage, '');
  end;
  SaveStringsToUTF8FileWithoutBOM(ExpandConstant('{param:OUT}'), Report, False);
end;
