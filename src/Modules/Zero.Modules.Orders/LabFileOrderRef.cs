namespace Zero.Modules.Orders;

/// <summary>検査結果のファイルの指示の識別子の形（docs/specs/specimen-collection.md 4.4.1 の表）。</summary>
internal enum LabFileOrderRefForm
{
    /// <summary>欄が空。</summary>
    None,

    /// <summary>どちらの形でもない（検査用の数字の誤り、K のない番号、小文字、前後の空白を含む）。手の確かめに回る。</summary>
    Invalid,

    /// <summary>指示の ID（UUID）。</summary>
    OrderId,

    /// <summary>依頼番号（K と数字）。医療機関ごとに1から始まるので、別の医療機関の番号が自分の指示に当たりうる（4.4.2。自動の照合ではカナも照らす）。</summary>
    Number,
}

/// <summary>
/// ファイルの指示の識別子を、指示の ID に読んだもの（4.4.1）。文字から指示への読み方は <see cref="Read"/> の1か所だけに置く：読む所ごとに解くと、直し漏れた所で、
/// 番号で返った結果の「同じ検体かもしれない」の守り（6.2.1、#1133・#1145）が黙って効かなくなる。保存する文字（<c>order_ref_text</c>）は届いたまま変えない。
/// </summary>
/// <param name="Form">書いてあった形。</param>
/// <param name="Order">指す指示。空・書式の誤りと、この医療機関で付けていない番号は null。ID の形のときは、その指示があるかは確かめていない。</param>
internal readonly record struct LabFileOrderRef(LabFileOrderRefForm Form, LabOrderId? Order)
{
    /// <summary>届いた文字を読む。</summary>
    /// <param name="text">届いた文字（空は null でもよい）。</param>
    /// <param name="orderOfNumber">この医療機関の番号の指示を引く。付けていない番号は null を返す。</param>
    public static LabFileOrderRef Read(string? text, Func<LabOrderNumber, LabOrderId?> orderOfNumber)
    {
        ArgumentNullException.ThrowIfNull(orderOfNumber);
        if (string.IsNullOrEmpty(text))
        {
            return new(LabFileOrderRefForm.None, null);
        }

        if (LabOrderId.TryParse(text, out var id))
        {
            return new(LabFileOrderRefForm.OrderId, id);
        }

        return LabOrderNumber.TryParseExact(text, out var number)
            ? new(LabFileOrderRefForm.Number, orderOfNumber(number))
            : new(LabFileOrderRefForm.Invalid, null);
    }

    /// <summary>
    /// 報告の行と一緒に、その文字が番号なら指す指示の ID を引く SQL の式（番号でない・付けていないなら NULL）。形の判定はしない：列の値は <see cref="Read"/> が番号の形と読んだときだけ使う。
    /// </summary>
    /// <param name="report">orders.lab_report の別名（コードに書く定数だけを渡す）。</param>
    public static string NumberedOrderSql(string report) =>
        $"(SELECT lon.lab_order_id FROM orders.lab_order_number lon WHERE lon.tenant_id = {report}.tenant_id"
        + $" AND lon.number = CASE WHEN {report}.order_ref_text ~ '^K[0-9]{{7,10}}$' THEN substr({report}.order_ref_text, 2)::bigint END)";
}
