#Requires -Version 5.1
# 桥的连接文件（*.u8co-connect）的写法。读方和 Linux 侧写方是 api/u8co_api/connect_file.py，两边共用 api/tests/connection_vectors.json 核对。
# 同一套口令保护容器也用于配置备份（BackupCommon.ps1、api/u8co_api/sealed_file.py），外层 format 不同。
# 口令保护：PBKDF2-HMAC-SHA256 派生密钥，AES-256-CBC 加密，HMAC-SHA256 校验。

$script:ConnectFormat = "u8co-connect"
$script:ConnectIterations = 600000

function New-RandomBytes([int]$Count) {
    $bytes = New-Object byte[] $Count
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return , $bytes
}

function Get-HmacSha256([byte[]]$Key, [string]$Text) {
    $hmac = [System.Security.Cryptography.HMACSHA256]::new($Key)
    try { return , $hmac.ComputeHash([System.Text.Encoding]::ASCII.GetBytes($Text)) } finally { $hmac.Dispose() }
}

# 固定时间比较字节数组，避免提前返回泄露匹配长度。
function Test-FixedTimeEqual([byte[]]$Left, [byte[]]$Right) {
    if ($null -eq $Left -or $null -eq $Right -or $Left.Length -ne $Right.Length) { return $false }
    $diff = 0
    for ($i = 0; $i -lt $Left.Length; $i++) {
        $diff = $diff -bor ($Left[$i] -bxor $Right[$i])
    }
    return ($diff -eq 0)
}

# Windows 自带的 PBKDF2（bcrypt.dll，Windows 7、Server 2008 R2 起）。
# .NET Framework 4.7.2 起 Rfc2898DeriveBytes 才能指定 SHA-256，只装 API 服务的计算机可能更旧。
$script:BcryptSource = @"
using System;
using System.Runtime.InteropServices;

namespace U8Co.Scripts
{
    public static class Pbkdf2
    {
        const uint HmacFlag = 8;

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        static extern int BCryptOpenAlgorithmProvider(out IntPtr handle, string algorithm, string provider, uint flags);

        [DllImport("bcrypt.dll")]
        static extern int BCryptCloseAlgorithmProvider(IntPtr handle, uint flags);

        [DllImport("bcrypt.dll")]
        static extern int BCryptDeriveKeyPBKDF2(IntPtr prf, byte[] password, int passwordLength, byte[] salt, int saltLength,
            ulong iterations, byte[] key, int keyLength, uint flags);

        public static byte[] Sha256(byte[] password, byte[] salt, int iterations, int length)
        {
            IntPtr handle;
            Check(BCryptOpenAlgorithmProvider(out handle, "SHA256", null, HmacFlag));
            try
            {
                byte[] key = new byte[length];
                Check(BCryptDeriveKeyPBKDF2(handle, password, password.Length, salt, salt.Length, (ulong)iterations, key, length, 0));
                return key;
            }
            finally
            {
                BCryptCloseAlgorithmProvider(handle, 0);
            }
        }

        static void Check(int status)
        {
            if (status != 0)
            {
                throw new InvalidOperationException("BCrypt 0x" + status.ToString("x8"));
            }
        }
    }
}
"@

function Get-Pbkdf2Key([byte[]]$Secret, [byte[]]$Salt, [int]$Iterations, [int]$Length) {
    if ($env:OS -eq "Windows_NT") {
        if (-not ("U8Co.Scripts.Pbkdf2" -as [type])) { Add-Type -TypeDefinition $script:BcryptSource }
        return , [U8Co.Scripts.Pbkdf2]::Sha256($Secret, $Salt, $Iterations, $Length)
    }
    $kdf = [System.Security.Cryptography.Rfc2898DeriveBytes]::new($Secret, $Salt, $Iterations, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
    try { return , $kdf.GetBytes($Length) } finally { $kdf.Dispose() }
}

# 返回加密密钥和校验密钥。
function Get-ConnectKeys([string]$Password, [byte[]]$Salt, [int]$Iterations, [string]$Format = $script:ConnectFormat) {
    $master = Get-Pbkdf2Key ([System.Text.Encoding]::UTF8.GetBytes($Password)) $Salt $Iterations 32
    return [pscustomobject]@{
        Enc = (Get-HmacSha256 $master ($Format + "/enc"))
        Mac = (Get-HmacSha256 $master ($Format + "/mac"))
    }
}

function Invoke-AesCbc([byte[]]$Key, [byte[]]$Iv, [byte[]]$Data, [bool]$Encrypt) {
    $aes = [System.Security.Cryptography.Aes]::Create()
    try {
        $aes.Mode = [System.Security.Cryptography.CipherMode]::CBC
        $aes.Padding = [System.Security.Cryptography.PaddingMode]::PKCS7
        $aes.Key = $Key
        $aes.IV = $Iv
        if ($Encrypt) { $transform = $aes.CreateEncryptor() } else { $transform = $aes.CreateDecryptor() }
        try { return , $transform.TransformFinalBlock($Data, 0, $Data.Length) } finally { $transform.Dispose() }
    } finally { $aes.Dispose() }
}

function Get-ConnectTag([byte[]]$MacKey, $Header, [string]$Data, [string]$Format = $script:ConnectFormat) {
    $parts = @($Format, "1", $Header.kdf, [string]$Header.iterations, $Header.salt, $Header.cipher, $Header.mac, $Header.iv, $Data)
    return , (Get-HmacSha256 $MacKey ($parts -join "`n"))
}

# 明文文档。$Connection 有 bridge_url、secret、accounts、read_only_accounts、bridge_version、created_at。
function New-ConnectionText($Connection) {
    $document = [ordered]@{
        format             = $script:ConnectFormat
        version            = 1
        bridge_url         = [string]$Connection.bridge_url
        secret             = [string]$Connection.secret
        accounts           = [string[]]@($Connection.accounts)
        read_only_accounts = [string[]]@($Connection.read_only_accounts)
        bridge_version     = [string]$Connection.bridge_version
        created_at         = [string]$Connection.created_at
    }
    return (ConvertTo-Json -InputObject $document -Compress) + "`n"
}

# 加密后的外层文档。$Salt、$Iv 各 16 字节，每个文件随机取。
function Protect-ConnectionText([string]$Text, [string]$Password, [byte[]]$Salt, [byte[]]$Iv, [int]$Iterations = $script:ConnectIterations, [string]$Format = $script:ConnectFormat) {
    $keys = Get-ConnectKeys $Password $Salt $Iterations $Format
    $header = [ordered]@{
        kdf        = "pbkdf2-sha256"
        iterations = $Iterations
        salt       = [Convert]::ToBase64String($Salt)
        cipher     = "aes-256-cbc"
        mac        = "hmac-sha256"
        iv         = [Convert]::ToBase64String($Iv)
    }
    $data = [Convert]::ToBase64String((Invoke-AesCbc $keys.Enc $Iv ([System.Text.Encoding]::UTF8.GetBytes($Text)) $true))
    return [ordered]@{
        format     = $Format
        version    = 1
        encryption = $header
        data       = $data
        tag        = [Convert]::ToBase64String((Get-ConnectTag $keys.Mac $header $data $Format))
    }
}

# 先核对校验值再解密（测试和排查用）。
function Unprotect-ConnectionText($Envelope, [string]$Password, [string]$Format = $script:ConnectFormat) {
    $header = $Envelope.encryption
    $keys = Get-ConnectKeys $Password ([Convert]::FromBase64String($header.salt)) ([int]$header.iterations) $Format
    $expected = [Convert]::ToBase64String((Get-ConnectTag $keys.Mac $header $Envelope.data $Format))
    if ($expected -cne [string]$Envelope.tag) { throw "口令不正确，或文件已被修改" }
    $plain = Invoke-AesCbc $keys.Enc ([Convert]::FromBase64String($header.iv)) ([Convert]::FromBase64String($Envelope.data)) $false
    return [System.Text.Encoding]::UTF8.GetString($plain)
}

# 写进文件的内容：给了口令时加密。
function ConvertTo-ConnectionContent($Connection, [string]$Password) {
    $text = New-ConnectionText $Connection
    if ([string]::IsNullOrEmpty($Password)) { return $text }
    $envelope = Protect-ConnectionText $text $Password (New-RandomBytes 16) (New-RandomBytes 16)
    return (ConvertTo-Json -InputObject $envelope -Compress -Depth 4) + "`n"
}

# ---- 授权码与校验（共用 connection_vectors.json 的 pair 向量）----
# 授权码 = 地址 + 一次性口令的封装：类型(1) 端口(2) 主机 口令(10 字节) 校验(3)，Crockford Base32，每 4 位一组。
# 口令的 16 位 Base32 文本即在线领取协议的「口令」，用于校验值与连接文档的口令保护。

$script:PairAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"
$script:PairSalt = "u8co-pair/v1"
$script:PairClaimLabel = "u8co-pair/claim"
$script:PairIterations = 600000
$script:AuthCodeLabel = "u8co-auth/v1"

# Crockford Base32，高位在前，末位以 0 补齐。
function ConvertTo-Base32([byte[]]$Bytes) {
    $out = New-Object System.Text.StringBuilder
    $acc = 0
    $bits = 0
    foreach ($b in $Bytes) {
        $acc = ($acc -shl 8) -bor $b
        $bits += 8
        while ($bits -ge 5) {
            $bits -= 5
            [void]$out.Append($script:PairAlphabet[($acc -shr $bits) -band 31])
        }
        $acc = $acc -band ((1 -shl $bits) - 1)
    }
    if ($bits -gt 0) { [void]$out.Append($script:PairAlphabet[($acc -shl (5 - $bits)) -band 31]) }
    return $out.ToString()
}

# 地址为 IP 时返回 IPAddress，否则返回 $null；方括号内只能是 IPv6。
function ConvertTo-AuthIp([string]$Name) {
    $ip = $null
    if (-not [System.Net.IPAddress]::TryParse($Name.Trim("[", "]"), [ref]$ip)) { return $null }
    if ($ip.AddressFamily -eq [System.Net.Sockets.AddressFamily]::InterNetworkV6 -or $ip.ToString() -ceq $Name) { return $ip }
    return $null
}

# 地址的类型与字节：1 = IPv4，2 = IPv6，3 = 主机名（1 到 253 个字符）；与 pairing.py 的规则相同。
# 链路本地 IPv6 地址缺少接口信息，不能使用。
function Get-AuthHostPart([string]$HostName) {
    $name = $HostName.Trim()
    $ip = ConvertTo-AuthIp $name
    if ($null -ne $ip -and -not $ip.IsIPv6LinkLocal) {
        $bytes = $ip.GetAddressBytes()
        return [pscustomobject]@{ Kind = $(if ($bytes.Length -eq 4) { 1 } else { 2 }); Bytes = $bytes }
    }
    if ($null -ne $ip -or $name -cnotmatch '^[A-Za-z0-9._\-]{1,253}\z') {
        throw ("无法将地址 " + $HostName + " 写入授权码，请使用 -BridgeHost 指定目标计算机可访问的 IP 地址或主机名")
    }
    return [pscustomobject]@{ Kind = 3; Bytes = [System.Text.Encoding]::ASCII.GetBytes($name) }
}

function Format-AuthCode([string]$Text) {
    $groups = New-Object System.Collections.Generic.List[string]
    for ($i = 0; $i -lt $Text.Length; $i += 4) { $groups.Add($Text.Substring($i, [Math]::Min(4, $Text.Length - $i))) }
    return ($groups -join "-")
}

# 授权码文本；$Secret 为 10 字节随机口令。
function New-AuthCode([string]$HostName, [int]$Port, [byte[]]$Secret) {
    if ($Port -lt 1 -or $Port -gt 65535) { throw "授权码中的端口须在 1 到 65535 之间" }
    $part = Get-AuthHostPart $HostName
    $body = New-Object System.Collections.Generic.List[byte]
    $body.Add([byte]$part.Kind)
    $body.Add([byte]($Port -shr 8))
    $body.Add([byte]($Port -band 255))
    $body.AddRange([byte[]]$part.Bytes)
    $body.AddRange($Secret)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $label = [System.Text.Encoding]::ASCII.GetBytes($script:AuthCodeLabel)
        $hash = $sha.ComputeHash([byte[]](@($label) + @($body.ToArray())))
    } finally { $sha.Dispose() }
    $body.AddRange([byte[]]@($hash[0], $hash[1], $hash[2]))
    return (Format-AuthCode (ConvertTo-Base32 $body.ToArray()))
}

# 口令的规范形式：大写，去掉 - 与空白，O 按 0、I 与 L 按 1 处理。
function ConvertTo-PairCode([string]$Raw) {
    if ([string]::IsNullOrWhiteSpace($Raw)) { throw "口令不能为空" }
    $clean = ($Raw.ToUpperInvariant() -replace '[-\s]+', '')
    $clean = $clean.Replace('O', '0').Replace('I', '1').Replace('L', '1')
    if ($clean -cnotmatch '^[0-9ABCDEFGHJKMNPQRSTVWXYZ]{16}\z') {
        throw "口令格式无效，须为 16 位 Crockford Base32 字符"
    }
    return $clean
}

function Get-PairProof([string]$Code, [int]$Iterations = $script:PairIterations) {
    $norm = ConvertTo-PairCode $Code
    $key = Get-Pbkdf2Key ([System.Text.Encoding]::ASCII.GetBytes($norm)) ([System.Text.Encoding]::ASCII.GetBytes($script:PairSalt)) $Iterations 32
    $mac = Get-HmacSha256 $key $script:PairClaimLabel
    return [System.BitConverter]::ToString($mac).Replace("-", "").ToLowerInvariant()
}

function Test-PairProof([string]$Submitted, [string]$Expected) {
    if ([string]::IsNullOrEmpty($Submitted) -or $Submitted -cnotmatch '^[0-9a-f]{64}\z') { return $false }
    $left = [System.Text.Encoding]::ASCII.GetBytes($Submitted)
    $right = [System.Text.Encoding]::ASCII.GetBytes($Expected)
    return (Test-FixedTimeEqual $left $right)
}
