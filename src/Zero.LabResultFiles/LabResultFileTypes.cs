using System;
using System.Collections.Generic;

namespace Zero.LabResultFiles;

// 部品の口の型（docs/specs/lab-results-import.md 3.2 の「部品の口」、4節の形式）。部品は文字の書式までを確かめ、
// 患者番号・指示の識別子を ZERO の型に通すのは本体（Orders）が行う。record は使わない（コンパイラが許すものの一覧の外の型を参照するため。LR-13）。

/// <summary>読める形式（lab_result_source.format の値と 1 対 1）。</summary>
public enum LabResultFileFormat
{
    /// <summary>架空の区切り文字の形式 zero-fictional-v1（4節）。</summary>
    ZeroFictionalV1 = 1,
}

/// <summary>値の種類（4.3 の13）。</summary>
public enum LabResultValueKind
{
    /// <summary>数値（N）。</summary>
    Numeric = 1,

    /// <summary>文字（T）。</summary>
    Text = 2,
}

/// <summary>資源の上限（4.1）。形式の定義の定数で、医療機関の設定にしない。</summary>
public static class LabResultFileLimits
{
    /// <summary>ファイルの大きさの上限（1 MiB）。</summary>
    public const int MaxFileBytes = 1_048_576;

    /// <summary>1行のバイト数の上限（行の終わりの文字を除く）。</summary>
    public const int MaxLineBytes = 2_000;

    /// <summary>結果の行（R）の数の上限。</summary>
    public const int MaxResultRows = 5_000;

    /// <summary>1ファイルの報告（受付番号）の数の上限。</summary>
    public const int MaxReports = 1_000;
}

/// <summary>拒否の理由（符号・行の番号・欄の名前）。値そのものは持たない（応答・監査に値を出さないため）。</summary>
public sealed class LabResultFileRejection
{
    public LabResultFileRejection(string code, int? line, string? field)
    {
        _code = code;
        _line = line;
        _field = field;
    }

    /// <summary>拒否の符号（9節。例 field-invalid）。</summary>
    private readonly string _code;

    public string Code => _code;

    /// <summary>行の番号（見出し行が1）。ファイル全体の拒否では null。</summary>
    private readonly int? _line;

    public int? Line => _line;

    /// <summary>欄の名前（例 reportDate）。行や欄に結び付かない拒否では null。</summary>
    private readonly string? _field;

    public string? Field => _field;
}

/// <summary>報告の中の1項目（結果の行 R の 11〜19）。</summary>
public sealed class LabResultFileItem
{
    public LabResultFileItem(int line, string itemCode, string itemName, LabResultValueKind kind, string valueText, decimal? valueNumeric, string unit,
        decimal? referenceLow, decimal? referenceHigh, string referenceText, string labFlag)
    {
        _line = line;
        _itemCode = itemCode;
        _itemName = itemName;
        _kind = kind;
        _valueText = valueText;
        _valueNumeric = valueNumeric;
        _unit = unit;
        _referenceLow = referenceLow;
        _referenceHigh = referenceHigh;
        _referenceText = referenceText;
        _labFlag = labFlag;
    }

    private readonly int _line;


    public int Line => _line;

    private readonly string _itemCode;


    public string ItemCode => _itemCode;

    private readonly string _itemName;


    public string ItemName => _itemName;

    private readonly LabResultValueKind _kind;


    public LabResultValueKind Kind => _kind;

    /// <summary>届いたとおりの値の文字（7.40 の末尾の0も残す）。</summary>
    private readonly string _valueText;

    public string ValueText => _valueText;

    /// <summary>数値の値（Kind が Numeric のときだけ）。文字から数への変換はこの部品の1か所だけで行う（5.3）。</summary>
    private readonly decimal? _valueNumeric;

    public decimal? ValueNumeric => _valueNumeric;

    /// <summary>単位（空は「単位なし」）。届いたとおり。</summary>
    private readonly string _unit;

    public string Unit => _unit;

    private readonly decimal? _referenceLow;


    public decimal? ReferenceLow => _referenceLow;

    private readonly decimal? _referenceHigh;


    public decimal? ReferenceHigh => _referenceHigh;

    private readonly string _referenceText;


    public string ReferenceText => _referenceText;

    /// <summary>検査会社の印（空・H・L・HH・LL・A・P）。</summary>
    private readonly string _labFlag;

    public string LabFlag => _labFlag;
}

/// <summary>1つの報告（受付番号＝1検体の1回の報告。4.3 の2〜10 が同じ行の集まり）。</summary>
public sealed class LabResultFileReport
{
    public LabResultFileReport(int firstLine, string accessionNo, string orderRef, string patientNumber, string? subjectName, string subjectNameKana,
        DateOnly birthDate, string sex, DateOnly collectedOn, DateOnly reportedOn, IReadOnlyList<LabResultFileItem> items, string contentCanonical)
    {
        _firstLine = firstLine;
        _accessionNo = accessionNo;
        _orderRef = orderRef;
        _patientNumber = patientNumber;
        _subjectName = subjectName;
        _subjectNameKana = subjectNameKana;
        _birthDate = birthDate;
        _sex = sex;
        _collectedOn = collectedOn;
        _reportedOn = reportedOn;
        _items = items;
        _contentCanonical = contentCanonical;
    }

    /// <summary>この報告の最初の行の番号（report-changed などの拒否に使う）。</summary>
    private readonly int _firstLine;

    public int FirstLine => _firstLine;

    private readonly string _accessionNo;


    public string AccessionNo => _accessionNo;

    /// <summary>ファイルに書かれたとおりの指示の識別子（空を許す。書式は照合の側で確かめる）。</summary>
    private readonly string _orderRef;

    public string OrderRef => _orderRef;

    /// <summary>ファイルに書かれたとおりの患者番号（空を許す。書式は照合の側で確かめる）。</summary>
    private readonly string _patientNumber;

    public string PatientNumber => _patientNumber;

    /// <summary>結果の側の氏名（空なら null）。</summary>
    private readonly string? _subjectName;

    public string? SubjectName => _subjectName;

    private readonly string _subjectNameKana;


    public string SubjectNameKana => _subjectNameKana;

    private readonly DateOnly _birthDate;


    public DateOnly BirthDate => _birthDate;

    /// <summary>M・F・U のどれか。</summary>
    private readonly string _sex;

    public string Sex => _sex;

    private readonly DateOnly _collectedOn;


    public DateOnly CollectedOn => _collectedOn;

    private readonly DateOnly _reportedOn;


    public DateOnly ReportedOn => _reportedOn;

    /// <summary>項目（項目の符号の序数の順）。</summary>
    private readonly IReadOnlyList<LabResultFileItem> _items;

    public IReadOnlyList<LabResultFileItem> Items => _items;

    /// <summary>
    /// 中身の要約値の元の文字（5.3 の content_sha256 の作り方）：項目の符号の序数の順に並べた行ごとに、4.3 の2〜19 の欄を届いた文字のまま U+001F で区切り、
    /// 行を U+001E で区切ってつないだもの。要約値（SHA-256）は本体が計算する（部品は暗号の型を使わない）。
    /// </summary>
    private readonly string _contentCanonical;

    public string ContentCanonical => _contentCanonical;
}

/// <summary>検証を通ったファイルの中間の表現。</summary>
public sealed class LabResultFile
{
    public LabResultFile(string sourceCode, string senderBatchId, DateTimeOffset createdAt, int resultRowCount, IReadOnlyList<LabResultFileReport> reports)
    {
        _sourceCode = sourceCode;
        _senderBatchId = senderBatchId;
        _createdAt = createdAt;
        _resultRowCount = resultRowCount;
        _reports = reports;
    }

    private readonly string _sourceCode;


    public string SourceCode => _sourceCode;

    private readonly string _senderBatchId;


    public string SenderBatchId => _senderBatchId;

    private readonly DateTimeOffset _createdAt;


    public DateTimeOffset CreatedAt => _createdAt;

    private readonly int _resultRowCount;


    public int ResultRowCount => _resultRowCount;

    /// <summary>報告（ファイルの中で最初に現れた順）。</summary>
    private readonly IReadOnlyList<LabResultFileReport> _reports;

    public IReadOnlyList<LabResultFileReport> Reports => _reports;
}

/// <summary>読んだ結果：中間の表現か拒否のどちらか一方。</summary>
public sealed class LabResultFileReadResult
{
    private LabResultFileReadResult(LabResultFile? file, LabResultFileRejection? rejection)
    {
        _file = file;
        _rejection = rejection;
    }

    private readonly LabResultFile? _file;


    public LabResultFile? File => _file;

    private readonly LabResultFileRejection? _rejection;


    public LabResultFileRejection? Rejection => _rejection;

    internal static LabResultFileReadResult Accept(LabResultFile file) => new(file, null);

    internal static LabResultFileReadResult Reject(string code, int? line = null, string? field = null) => new(null, new LabResultFileRejection(code, line, field));
}
