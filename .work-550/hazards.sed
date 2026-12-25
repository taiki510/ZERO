/^### HZ-528 /,/^### HZ-529 /{
/^- 文書に差し込んだ値（#550。/{
s/（#550。作成・確定・取り込みは実装した。印刷・交付・画面はまだない）/（#550。作成・確定・取り込み・印刷・交付は実装した。画面はまだない）/
s/危険事象は HZ-588・HZ-589。$/危険事象は HZ-588・HZ-589。文書に差し込んだ値は、同じ患者へ結び付け直すと「今の値」に戻るが、前の結び付けの確認は引き継がない。今の結び付けで医師が確認するまで、渡すための印刷・写し・交付を止める（6.8 の表の7）。確かめている試験（印刷・交付。`tests\/Zero.Api.Tests\/Documents\/Issue550<略号>Tests.cs`）：RelinkedPrint `J1_J3_DOC18_DOC20_…`・`J2_DOC18_DOC20_DOC23_…`・`J6_DOC19_HZ596_…`・`J7_DOC19_…`／OutputRule `DOC18_HZ585_a_review_of_one_of_two_relinked_reports_is_not_enough_to_print_copy_or_hand_over`。/
}
/^  - 記録への引用（M3-06、#535）/a\
  - **記録の版の印刷（REQ-324 の3・5。#550 の D。まだ作っていない）**：検査結果を引用した記録の版を紙にして院外に出した後に、結び付けが取り消されても、確認した医師への知らせに、引用した記録の版も、その版を印刷したかも出ない。文書（差し込んだ版と印刷の有無が知らせに出る）と違い、「結び付け直した後の確認まで刷らせない」だけでは、確認の後に刷った紙に気づけない。止める条件と知らせに足す項目を、D の受入テストの前に決める（`documents.md` 14節の11。PR #1198 の臨床安全の再確認 R2）。
}
/^### HZ-540 /,/^### HZ-541 /{
/^- 文書に差し込んだ値（#550。/{
s/（#550。作成・確定・取り込みは実装した。印刷・交付・画面はまだない）/（#550。作成・確定・取り込み・印刷・交付は実装した。画面はまだない）/
s/確かめる予定：DOC-12・DOC-16・DOC-18・DOC-20。$/医師が確かめた知らせは、同じ中身の訂正がもう一度拒まれても戻らず、違う中身なら戻って、渡すための印刷・交付をまた止める。写しには「※取り込めていない訂正あり」と刷る。確かめている試験（`tests\/Zero.Api.Tests\/Documents\/Issue550<略号>Tests.cs`）：Print `DOC18_K4_HZ540_a_blocked_correction_stops_the_print_until_a_physician_acknowledges_it_and_only_a_different_one_stops_it_again`／CopyPrint `DOC19_HZ540_a_blocked_correction_is_shown_under_the_value_of_a_copy`。/
}
}
/^### HZ-585 /,/^### HZ-586 /{
/^- まだ確かめていないこと/i\
- 対策（印刷・交付。#550 の C）：渡すときと写しを刷るときにも、差し込んだ値を**今の結び付けで**確認した医師がいることを確かめる（6.8 の表の7。結び付けを取り消して同じ患者へ結び付け直した後、確認の前は 409 `lab-result-unreviewed`）。渡すための印刷・送り直し・交付・写しのすべてに効く。\
- 確かめている試験（印刷・交付。#550 の C）：RelinkedPrint `J1_J3_DOC18_DOC20_the_document_waits_for_a_physician_to_review_the_result_linked_again_and_that_physician_is_told_when_the_link_is_cancelled_again`・`J2_…`・`J4a_…`・`J4b_…`・`J4c_…`・`J5_…`・`J6_DOC19_HZ596_…`・`J7_DOC19_…`／OutputRule `DOC18_HZ585_a_review_of_one_of_two_relinked_reports_is_not_enough_to_print_copy_or_hand_over`／PrintOrder `DOC29_K2_…`（操作の順番を入れ替えても、渡せた時点の条件が成り立つ）。
}
/^### HZ-586 /,/^### HZ-587 /{
/^- まだ確かめていないこと/i\
- 起こりうること・対策（測定の一覧。#550 の C）：紹介状の測定の一覧に、血圧の上だけを差し込む、別の日の上と下を並べる。一覧でも、候補・保存・DB・取り込みのすべてで、1つの予診の版の上と下の組だけを受け、紙に「血圧 138/82 mmHg（…測定）」と1行で刷る（6.3・6.4・6.8）。\
- 確かめている試験（#550 の C）：NoticeAndCandidate `DOC06_K5_HZ586_blood_pressure_in_the_list_of_measurements_is_offered_inserted_and_printed_only_as_a_pair`・`DOC06_K5_an_unchanged_pair_can_be_saved_again_and_the_correction_keeps_it`／PrintDatabase `DOC06_K5_HZ586_the_database_takes_a_pair_in_the_list_of_measurements_only_with_two_different_ids_and_two_values`／PrintExport `DOC27_K5_HZ586_a_pair_and_an_old_row_with_only_the_upper_pressure_are_imported_and_a_wrong_pair_is_refused`。
/^  - 手で入れる値の打ち間違いは/a\
  - #550 の C より前に、測定の一覧へ上だけ・下だけを差し込んだ行は、そのまま残る（紙には項目の名前つきの1行で出る。11節の X3）。
}
/^### HZ-587 /,/^### HZ-588 /{
/^- まだ確かめていないこと/i\
- 確かめている試験（印刷。#550 の C）：Print `DOC18_HZ597_HZ587_the_value_is_printed_with_its_own_date_and_a_value_changed_by_hand_never_with_the_date_of_the_source`。
}
/^### HZ-588 /,/^### HZ-589 /{
/^- まだ確かめていないこと/i\
- 確かめている試験（印刷・件数。#550 の C）：CountsAndReview `DOC36_HZ589_which_changes_need_attention_before_and_after_the_handover`／CopyPrint `DOC19_HZ588_an_updated_outcome_of_a_disease_is_shown_as_a_newer_version_and_not_as_a_correction`。
}
/^### HZ-589 /,/^### HZ-590 /{
/^- まだ確かめていないこと/i\
- 起こりうること（結び付け直しと写し。#550 の C）：結び付けを取り消した後に、同じ患者へ結び付け直すと、医師が確認する前でも文書が渡せる状態に戻る。窓口が紙を渡した後に（または、医師が写しを紹介先・開示先に出した後に）、やはり別の患者の結果だったと分かって、もう一度取り消す。知らせの相手は、その結び付けを確認・指示した医師だけなので、どの医師にも出ない（PR #1187 の臨床安全 R4、PR #1198 の臨床安全 S1）。または、写しだけを院外に出した文書が、取消の知らせに「渡していない」とだけ出て、医師が、紙は外に出ていないと読む（同 S2）。\
- 対策（同）：差し込んだ検査結果の値を、今の結び付けで確認した医師がいなければ、渡すための印刷・写しの印刷・それぞれの送り直し・交付を 409 で止める（6.8 の表の7）。結び付け直した後に刷った・渡した紙には、写しも含めて、その結び付けを確認した医師が必ずいるので、次の取消の知らせが届く。確認を待っている文書は「対応が要る」に数える（6.10）。取消の知らせは、渡すために刷ったか、渡したか（最後の日）、写しを刷った目的と日を、別の項目で返す（6.7）。\
- 確かめている試験（印刷・交付・知らせ。#550 の C）：Print `DOC18_DOC19_DOC20_HZ589_when_a_source_changes_after_the_print_the_new_print_the_same_print_again_and_the_handover_stop_and_the_copy_shows_the_state`／RelinkedPrint `J1_J3_…`・`J2_…`・`J5_…`・`J6_…`・`J7_…`／CopyPrint `DOC19_HZ589_a_copy_with_values_of_another_patient_needs_exactly_the_rows_that_are_of_another_patient_now`・`DOC19_HZ589_a_copy_is_stopped_while_the_sources_cannot_be_read_and_a_version_without_lab_results_is_not`／NoticeAndCandidate `DOC17_K8_HZ589_the_notice_says_for_each_version_whether_it_was_printed_to_hand_out_handed_over_or_went_out_as_a_copy`・`DOC16_DOC17_HZ589_the_version_that_was_handed_over_is_still_named_after_the_value_was_removed_or_the_document_cancelled`／Handover `DOC20_DOC23_the_same_handover_sent_again_answers_that_it_was_recorded_even_if_the_document_must_not_be_handed_over_now`／CountsAndReview `DOC36_HZ589_which_changes_need_attention_before_and_after_the_handover`・`DOC36_HZ589_while_the_lab_results_cannot_be_read_needs_attention_is_unknown_and_never_zero`／PrintOrder `DOC29_K2_…`／OutputRule `DOC18_HZ585_…`。画面の文は `documents.md` 20.18 の7（まだ決めていない）。
/^  - 渡した紙の回収・患者と紹介先への連絡は/i\
  - 結び付け直す**前に**渡していた紙・刷っていた写しは、上の対策では止まらない。医師が1回目の知らせを既読にした後に、誰も確認しないうちにもう一度取り消されると、2回目の知らせは誰にも出ない（`documents.md` 14節の4。#1199 で直す。その取り込みの後に、渡した版・写しを刷った版が2回目の知らせに出ることを確かめる）。1回目の知らせを結び付け直しの後に読むと、「今は同じ患者に結び付け直されている」の印が付いているので、解決したと読んで、紙を回収しないことがある。患者を開けば「対応が要る」に出るが、開かなければ気づかない。
}
/^### HZ-590 /,/^### HZ-591 /{
/^- まだ確かめていないこと/i\
- 対策（印刷・交付。#550 の C）：印刷・交付の判定と、行に残す版の番号に、1回だけ読んだ同じ基本情報を使う（別々に読むと、間に入った誤った訂正を、確かめた印として残す）。頭の高さが増えた分は本文の段から引き、頭を切らない。氏名が長ければ行を分け、字を落とさない。\
- 確かめている試験（印刷・交付。#550 の C）：Print `DOC18_REQ332_every_page_of_a_three_page_document_has_the_name_birth_date_version_print_time_and_page_number_and_no_line_is_lost`・`DOC18_HZ590_after_a_change_of_name_the_clerk_must_acknowledge_the_registration_seen_and_the_paper_keeps_the_name_of_the_finalization`・`DOC18_DOC20_HZ590_the_registration_in_between_with_a_wrong_birth_date_is_not_accepted_as_the_one_seen_for_the_print_nor_the_handover`・`DOC18_HZ590_a_corrected_birth_date_cannot_be_acknowledged_away_and_needs_a_correction_by_a_physician`・`DOC18_K1_HZ590_a_birth_date_corrected_while_the_request_waits_never_leaves_a_row_that_acknowledges_a_wrong_registration`／Handover `DOC20_HZ590_the_name_acknowledged_for_the_print_must_be_acknowledged_again_for_the_handover`／CopyPrint `DOC19_HZ590_a_copy_is_not_stopped_by_a_change_of_registration_but_every_page_says_it_without_the_new_values`／PaperUnit `DOC19_HZ590_a_taller_header_takes_lines_from_the_body_instead_of_cutting_it`・`DOC18_HZ590_a_field_that_continues_is_named_on_the_next_page_and_a_long_name_is_never_split_between_pages`。サーバーが返す中身までで、紙に刷った見え方はまだ（画面は E）。
}
/^### HZ-591 /,/^### HZ-592 /{
/^- まだ確かめていないこと/i\
- 確かめている試験（印刷・交付。#550 の C）：Print `DOC18_DOC20_DOC36_a_version_that_must_not_be_handed_over_stops_the_list_the_print_and_the_handover_with_the_same_code`・`DOC18_a_draft_that_was_never_finalized_cannot_be_printed_or_handed_over`・`DOC18_DOC23_sending_the_same_print_again_does_not_give_the_paper_once_the_version_must_not_be_handed_over`／Handover `DOC20_HZ591_a_paper_printed_before_a_correction_cannot_be_recorded_as_handed_over_and_discarding_the_correction_lets_it`・`DOC20_REQ332_a_version_that_was_not_printed_to_hand_out_needs_an_acknowledgement_that_stays_in_the_row`／PrintOrder `DOC29_K2_…`。
}
/^### HZ-592 /,/^### HZ-593 /{
/^- まだ確かめていないこと/i\
- 対策（渡し方。#550 の C）：使える渡し方がなくなって、渡したことを記録できなくなるのを、API・DB・取り込みで防ぐ（窓口で手渡しは使わないにできず、符号も変えられない。7.3）。\
- 確かめている試験（交付。#550 の C）：Handover `DOC20_REQ332_printing_is_not_handing_over_and_the_record_keeps_the_version_encounter_method_staff_and_the_time_of_the_server`・`DOC20_HZ006_the_encounter_of_the_handover_must_be_a_live_encounter_of_this_patient_today`・`DOC21_the_state_of_each_version_follows_the_facts_handed_corrected_after_the_handover_and_cancelled_after_the_handover`・`DOC20_K7_HZ592_…`・`DOC01_DOC20_DOC32_K7_…`／PrintDatabase `DOC20_HZ592_the_database_refuses_a_handover_of_another_patient_or_version_or_by_an_unknown_method`・`DOC20_K7_HZ592_the_app_connection_cannot_switch_off_or_delete_the_method_of_handing_over_at_the_window_nor_change_its_code`／OutputRule `DOC27_HZ308_each_tampering_of_a_print_a_handover_a_method_or_a_setting_is_refused_by_its_own_rule`・`DOC21_HZ592_HZ596_…`。
}
/^### HZ-595 /,/^### HZ-596 /{
/^- まだ確かめていないこと/i\
- 確かめている試験（#550 の C）：CountsAndReview `DOC22_REQ333_…` の4本（交付まで経過を出さない、暦と日本の日付、渡し直し・訂正の版・取消した文書、設定が読めないとき）／PaperUnit `DOC22_HZ595_the_elapsed_time_follows_the_calendar_at_the_end_of_a_month`（10-31 から2月の末日など）。
}
/^### HZ-596 /,/^### HZ-597 /{
/^- まだ確かめていないこと/i\
- 起こりうること・対策（写しの回り道。#550 の C）：渡すための印刷が「結果が未確認」で止まったときに、代わりに写しを刷って紹介先に出す。写しも同じ条件で止める（6.8）。\
- 確かめている試験（写し。#550 の C）：CopyPrint `DOC19_HZ596_every_page_of_a_copy_says_that_it_is_a_copy_and_which_version_replaced_it_or_that_the_document_was_cancelled`・`DOC19_HZ589_a_copy_with_values_of_another_patient_…`・`DOC19_REQ701_only_a_physician_can_print_a_copy_…`／RelinkedPrint `J6_DOC19_HZ596_a_copy_is_not_a_way_around_and_the_physician_who_reviewed_the_new_link_is_told_which_copies_went_out`・`J7_DOC19_…`／OutputRule `DOC21_HZ592_HZ596_an_old_version_of_a_cancelled_document_says_cancelled_and_its_copy_also_says_it_was_replaced`。
}
/^### HZ-597 /,/^### HZ-598 /{
/^- まだ確かめていないこと/i\
- 確かめている試験（印刷。#550 の C）：Print `DOC18_HZ597_HZ587_the_value_is_printed_with_its_own_date_and_a_value_changed_by_hand_never_with_the_date_of_the_source`。
}
/^### HZ-598 /,/^### HZ-599 /{
/^- まだ確かめていないこと/i\
- 起こりうること・対策（候補の続き。#550 の C）：候補が読みの口の件数で切れ、欄に当たる値が1件も出ず、続きへ進む道もないので「ほかにない」と読む。切れたら、欄に当たる行がなくても続きの日付を返す（6.3）。\
- 確かめている試験（候補の続き。#550 の C）：NoticeAndCandidate `DOC35_K6_HZ598_when_the_read_is_cut_the_first_answer_may_be_empty_but_leads_to_the_older_values_each_exactly_once`／Implementation `K6_HZ598_a_read_cut_with_nothing_for_the_field_still_continues_and_a_read_of_one_day_says_there_is_more_without_repeating_it`。
}
