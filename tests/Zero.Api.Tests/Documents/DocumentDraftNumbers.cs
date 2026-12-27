namespace Zero.Api.Tests.Documents;

/// <summary>
/// 文書の下書きの保存・前回の写し・確定の本文に、見ている下書きの版・試みの番号（versionNumber・attemptNumber）を入れるか（#1306。docs/specs/documents.md 6.4・6.5）。
/// 今のサーバーは知らない項目を 400 で断るので、既にある試験の本文には入れない。**実装の PR で true にする**（番号を必ず求める作りになると、false のままでは既にある文書の試験が 400 で落ちる）。
/// #1306 の受入試験（Issue1306*）は、この値によらず、番号を入れるか除くかを自分で決める。
/// </summary>
internal static class DocumentDraftNumbers
{
    public static bool InBodies => false;
}
