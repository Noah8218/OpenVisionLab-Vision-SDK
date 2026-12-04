using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace OpenVisionLab.FirstInspection;

internal static class SlotBenchmarkReport
{
    internal static void Write(string path, BenchmarkManifest manifest, IReadOnlyList<BenchmarkRow> rows, object summary, string? externalKind,
        JsonElement? providerEvidence)
    {
        bool hasHalcon = externalKind != null;
        bool selfTest = externalKind == "ImporterSelfTest";
        JsonElement stats = JsonSerializer.SerializeToElement(summary);
        var html = new StringBuilder("""
            <!doctype html><html lang="ko"><meta charset="UTF-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>슬롯 검사 비교</title><style>
            body{font-family:system-ui,sans-serif;line-height:1.5;margin:2rem auto;padding:0 1.2rem;max-width:90rem;color:#182633;background:#fff}
            h1,h2{line-height:1.2}a{color:#074f86}table{border-collapse:collapse;font-variant-numeric:tabular-nums;font-size:.9rem}
            th,td{border-bottom:1px solid #c9d3da;padding:.45rem .65rem;text-align:left;vertical-align:top}thead{background:#edf3f6}
            .table{overflow-x:auto}small{display:block;color:#475663}.links a{display:inline-block;margin-right:.7rem}
            </style><body><main><h1>슬롯 검사 비교</h1>
            """);
        html.Append("<p>").Append(H(manifest.DatasetId)).Append(" · ").Append(H(manifest.ConditionId)).Append(" · ")
            .Append(H(manifest.Split)).Append(" · 단면 ").Append(H(manifest.SectionId)).Append(" · 단위 px</p>");
        html.Append("<p>입력 ").Append(rows.Count).Append("장. 독립 폭 정답 ")
            .Append(rows.Count(r => r.TruthWidthPx.HasValue)).Append("장, 독립 자세 ")
            .Append(rows.Count(r => r.Sample.Pose != null)).Append("장. ")
            .Append(providerEvidence.HasValue ? "<a href='#providers'>업체별 제출 상태</a>" : selfTest ? "외부 열은 포맷 시험용 합성값입니다. HALCON 실측 결과는 없습니다." :
                hasHalcon ? "HALCON 수치는 외부에서 제공한 실행 기록입니다." : "HALCON 실행 결과 미제공.").Append("</p>");
        html.Append("<h2>실행 결과</h2><div class='table'><table><thead><tr><th>경로</th><th>실행 / 전체</th><th>측정</th><th>미측정</th><th>오류</th><th>미실행</th><th>유출 / 확정 불량</th><th>오거절 / 확정 양품</th><th>폭 절대오차 p95 (px)</th><th>검사 p95 (ms)</th></tr></thead><tbody>");
        void Lane(string label, JsonElement s)
        {
            html.Append("<tr><th>").Append(H(label)).Append("</th>");
            Cell(html, s.GetProperty("Attempted") + " / " + s.GetProperty("Cases"));
            foreach (string key in new[] { "Measured", "NotMeasured", "Faulted", "NotRun" }) Cell(html, s.GetProperty(key).ToString());
            foreach (var item in new[] { ("Bad", "FalseAcceptsOnBad"), ("Good", "FalseRejectsOnGood") })
            {
                int count = s.GetProperty("ClassOutcomes").EnumerateArray().Single(g => g.GetProperty("TruthClass").GetString() == item.Item1).GetProperty("Cases").GetInt32();
                Cell(html, count == 0 ? "정답 없음" : s.GetProperty(item.Item2) + " / " + count);
            }
            JsonElement errors = s.GetProperty("WidthAccuracy").GetProperty("AbsoluteErrorPx");
            Cell(html, Number(errors.GetProperty("P95")) + " (n=" + errors.GetProperty("Count") + ")");
            Cell(html, Number(s.GetProperty("InspectionMs").GetProperty("P95")));
            html.Append("</tr>");
        }
        Lane("SDK 검출 자세", stats.GetProperty("SdkDetected"));
        Lane("SDK 독립 정답 자세", stats.GetProperty("SdkAtTruthPose"));
        if (hasHalcon) Lane(selfTest ? "가져오기 자체시험 (합성)" : "HALCON 외부 기록", stats.GetProperty("Halcon"));
        html.Append("</tbody></table></div><p>검사 시간은 디코딩된 영상에서 측정합니다. 정답 자세 경로는 매칭을 건너뜁니다. 미측정·미실행은 오차 통계에 넣지 않으며 전체 건수에는 남습니다.</p>");
        if (providerEvidence is JsonElement providers)
        {
            html.Append("<h2 id='providers'>업체별 제출 상태</h2><p>외부 실행으로 제출된 기록 ")
                .Append(providers.GetProperty("ExternalExecutionCount").GetInt32()).Append("건. <a href='providers.json'>시편별 비교 분모와 타이밍 조건</a></p>")
                .Append("<div class='table'><table><thead><tr><th>업체</th><th>제출 구분</th><th>제출 행 / 시편</th><th>측정</th><th>미측정</th><th>오류</th></tr></thead><tbody>");
            foreach (var lane in providers.GetProperty("Providers").EnumerateArray())
            {
                string kind = lane.GetProperty("Status").GetString()!;
                html.Append("<tr><th>").Append(H(lane.GetProperty("Engine").GetString())).Append("</th>");
                Cell(html, kind switch { "ImporterSelfTest" => "가져오기 자체시험 (합성)", "ExternalExecution" => "외부 실행 제출", _ => "미제공" });
                Cell(html, lane.GetProperty("SubmittedRows") + " / " + lane.GetProperty("ManifestCases"));
                if (kind == "NotProvided") html.Append("<td colspan='3'>실행 기록 없음</td>");
                else
                {
                    var counts = lane.GetProperty(kind == "ImporterSelfTest" ? "ImporterSelfTest" : "Execution");
                    foreach (string key in new[] { "Measured", "NotMeasured", "Faulted" }) Cell(html, counts.GetProperty(key).ToString());
                }
                html.Append("</tr>");
            }
            html.Append("</tbody></table></div>");
        }
        html.Append("<p class='links'><a href='summary.json'>분모·판정·쌍별 통계</a><a href='rows.json'>프레임별 수치</a><a href='manifest.input.json'>입력 명세</a><a href='provenance.json'>단면·버전·해시</a>");
        html.Append("<a href='external-request.json'>단면·원본 해시 비교 요청서</a>");
        if (hasHalcon) html.Append("<a href='halcon.input.json'>외부 제공 원본</a>");
        html.Append("</p><h2>프레임별 근거</h2><div class='table'><table><thead><tr><th>프레임 / 정답</th><th>SDK 검출 자세</th><th>SDK 정답 자세</th><th>위치 / 각도 오차</th>");
        if (hasHalcon) html.Append(selfTest ? "<th>포맷 시험용 합성값</th>" : "<th>HALCON 외부 기록</th>");
        html.Append("<th>관측 차이</th></tr></thead><tbody>");
        foreach (var r in rows)
        {
            html.Append("<tr><th>").Append(H(r.Id)).Append("<small>").Append(H(r.TruthClass)).Append(" · ")
                .Append(F(r.TruthWidthPx)).Append(" px</small></th>");
            LaneCell(html, r.EvidenceDirectory, "detected", r.Detected);
            LaneCell(html, r.EvidenceDirectory, "at-truth-pose", r.AtTruthPose);
            Cell(html, F(r.PositionErrorPx) + " px / " + F(r.AngleErrorDegrees) + "°");
            if (r.Halcon != null) Cell(html, r.Halcon.Status + " · " + r.Halcon.Decision + " · " + F(r.Halcon.WidthPx) +
                " px" + (r.Halcon.Reason == null ? "" : " · " + r.Halcon.Reason));
            Cell(html, r.Diagnosis switch
            {
                "WidthReturnedOnAbsentTarget" => "대상 부재인데 폭 반환",
                "NoWidthOnAbsentTarget" => "대상 부재, 폭 없음",
                "NoIndependentPose" => "독립 자세 없음",
                "BothMeasured" => "두 경로 모두 측정",
                "DetectedPoseOnlyMeasured" => "검출 자세에서만 측정",
                "DatumRejectedButTruthPoseMeasured" => "기준점 거절, 정답 자세에서는 측정",
                "OnlyTruthPoseMeasured" => "정답 자세에서만 측정",
                _ => "두 경로 모두 폭 없음"
            }); html.Append("</tr>");
        }
        html.Append("</tbody></table></div></main></body></html>");
        File.WriteAllText(path, html.ToString(), new UTF8Encoding(false));
    }

    private static void LaneCell(StringBuilder html, string directory, string stem, BenchmarkLane? lane)
    {
        if (lane == null) { Cell(html, "미실행"); return; }
        html.Append("<td>").Append(H(lane.Status)).Append(" · ").Append(H(lane.Decision)).Append(" · ")
            .Append(F(lane.WidthPx)).Append(" px");
        if (lane.Stage != null) html.Append("<small>").Append(H(lane.Stage)).Append(" / ").Append(H(lane.Reason)).Append("</small>");
        html.Append("<small><a href=\"").Append(directory).Append('/').Append(stem).Append(".png\">오버레이</a> · <a href=\"")
            .Append(directory).Append('/').Append(stem).Append(".json\">원시 결과</a></small></td>");
    }

    private static void Cell(StringBuilder html, string value) => html.Append("<td>").Append(H(value)).Append("</td>");
    private static string H(string? value) => WebUtility.HtmlEncode(value) ?? "";
    private static string F(double? value) => value?.ToString("0.###", CultureInfo.InvariantCulture) ?? "—";
    private static string Number(JsonElement number) => number.ValueKind == JsonValueKind.Null ? "—" : F(number.GetDouble());
}
