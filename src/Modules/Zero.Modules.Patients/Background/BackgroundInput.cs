using System.Text.Json;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Patients.Background;

/// <summary>
/// 書き込みの本文の検査（docs/specs/patient-background.md 4節の「共通の文字の決まり」と 6節）。誤りの文は決まった文だけで、入力の値を含めない。
/// 自由記述は前後の空白を除いて1文字以上。制御文字（改行は理由だけ許す）・書式の文字・対になっていないサロゲートを拒む。
/// </summary>
internal static class BackgroundInput
{
    public static string? Required(PatientBody input, string field, int max, string emptyMessage)
    {
        var value = Optional(input, field, max);
        if (value is null && !input.Errors.ContainsKey(field))
        {
            input.Errors[field] = [emptyMessage];
        }

        return value;
    }

    public static string? Optional(PatientBody input, string field, int max)
    {
        var raw = input.String(field, "文字で入れてください");
        if (string.IsNullOrWhiteSpace(raw) || raw.Trim(' ', '　').Length == 0)
        {
            return null;
        }

        if (DemographicsInput.HasForbiddenCharacters(raw))
        {
            input.Errors[field] = [DemographicsInput.InvalidCharacters];
            return null;
        }

        var text = raw.Trim(' ', '　');
        if (text.EnumerateRunes().Count() > max)
        {
            input.Errors[field] = [$"{max}文字以内で入れてください"];
            return null;
        }

        return text;
    }

    /// <summary>取り消しの理由（必須。1〜500文字、改行を許す）。</summary>
    public static string? Reason(PatientBody input)
    {
        var reason = DemographicsInput.NormalizeReason(input.String("reason", "理由は文字で入れてください"), input.Errors, out var invalid);
        if (reason is null && !invalid && !input.Errors.ContainsKey("reason"))
        {
            input.Errors["reason"] = ["取り消す理由を入れてください"];
        }

        return reason;
    }

    public static Guid? Id(PatientBody input, string field, string message, bool required = true)
    {
        var text = input.String(field, message);
        if (text is null)
        {
            if (required && !input.Errors.ContainsKey(field))
            {
                input.Errors[field] = [message];
            }

            return null;
        }

        if (!Guid.TryParse(text, out var id) || id == Guid.Empty)
        {
            input.Errors[field] = [message];
            return null;
        }

        return id;
    }

    public static PatientId? Patient(PatientBody input)
    {
        var text = input.String("patientId", "患者の指定が正しくありません");
        if (PatientId.TryParse(text, out var patient))
        {
            return patient;
        }

        input.Errors["patientId"] = ["患者の指定が正しくありません"];
        return null;
    }

    public static string? Source(PatientBody input, string section)
    {
        var source = input.String("source", "出どころを選んでください");
        if (!BackgroundSource.IsValid(source, section))
        {
            input.Errors["source"] = ["出どころを選んでください"];
            return null;
        }

        return source;
    }

    /// <summary>件の内容（作成・訂正で共通）。区分ごとの項目だけを読む。誤りは input.Errors に入れて null。</summary>
    public static BackgroundEntryVersionRow? Content(PatientBody input, string section)
    {
        switch (section)
        {
            case BackgroundSection.MedicalHistory:
            {
                var name = Required(input, "conditionName", 200, "病名を入れてください");
                var period = Optional(input, "period", 100);
                var note = Optional(input, "note", 1000);
                var source = Source(input, section);
                return name is null || source is null || input.Errors.Count > 0 ? null : new MedicalHistoryEntryVersionRow
                {
                    Section = section, ChangeKind = EntryChange.Created, Status = EntryChange.Active, ConditionName = name, Period = period, Note = note, Source = source,
                };
            }

            case BackgroundSection.OutsideMedication:
            {
                var drug = Required(input, "drugName", 200, "薬の名前を入れてください");
                var dosage = Optional(input, "dosage", 500);
                var source = Source(input, section);
                var prescriber = Prescriber(input);
                return drug is null || source is null || prescriber is null || input.Errors.Count > 0 ? null : new OutsideMedicationEntryVersionRow
                {
                    Section = section, ChangeKind = EntryChange.Created, Status = EntryChange.Active, DrugName = drug, Dosage = dosage,
                    PrescriberKind = prescriber.Value.Kind, PrescriberName = prescriber.Value.Name, Source = source,
                };
            }

            default:
            {
                var cause = Required(input, "cause", 200, "原因を入れてください");
                var symptom = Optional(input, "symptom", 1000);
                return cause is null || input.Errors.Count > 0 ? null : new AllergyEntryVersionRow
                {
                    Section = section, ChangeKind = EntryChange.Created, Status = EntryChange.Active, Cause = cause, Symptom = symptom,
                };
            }
        }
    }

    private static (string Kind, string? Name)? Prescriber(PatientBody input)
    {
        const string message = "処方元を選んでください";
        if (input.Element("prescriber") is not { ValueKind: JsonValueKind.Object } element)
        {
            input.Errors["prescriber"] = [message];
            return null;
        }

        try
        {
            string? kind = null, name = null;
            var sawKind = false;
            foreach (var property in element.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "kind" when !sawKind && property.Value.ValueKind == JsonValueKind.String:
                        kind = property.Value.GetString();
                        sawKind = true;
                        break;
                    case "name" when property.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null:
                        name = property.Value.ValueKind == JsonValueKind.Null ? null : property.Value.GetString();
                        break;
                    default:
                        input.Errors["prescriber"] = [message];
                        return null;
                }
            }

            if (kind == "otc_supplement" && string.IsNullOrWhiteSpace(name))
            {
                return (kind, null);
            }

            if (kind != "institution" || string.IsNullOrWhiteSpace(name) || name.Trim(' ', '　').Length == 0)
            {
                input.Errors["prescriber"] = [kind == "institution" ? "処方した医療機関の名前を入れてください" : message];
                return null;
            }

            if (DemographicsInput.HasForbiddenCharacters(name))
            {
                input.Errors["prescriber"] = [DemographicsInput.InvalidCharacters];
                return null;
            }

            var text = name.Trim(' ', '　');
            if (text.EnumerateRunes().Count() > 200)
            {
                input.Errors["prescriber"] = ["200文字以内で入れてください"];
                return null;
            }

            return (kind, text);
        }
        catch (InvalidOperationException)
        {
            input.Errors["prescriber"] = [PatientBody.NotUtf8];
            return null;
        }
    }
}
