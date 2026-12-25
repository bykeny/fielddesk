#!/usr/bin/env python3
"""Score a FieldDesk eval run and fail (exit 1) if quality dropped. Standard library only.

  python evals/eval_gate.py --suite smoke --cases evals/cases.json \
      --results out/results.json --thresholds evals/thresholds.json \
      --baseline evals/baseline.json --summary "$GITHUB_STEP_SUMMARY"

Suites: retrieval (all cases, no LLM) | smoke (smoke cases) | full (all cases)
"""
import argparse, json, math, os, sys

K = 5
RISKY = {"ResetDevice"}


def load(path):
    with open(path, encoding="utf-8") as f:
        return json.load(f)


def ratio(values):
    values = list(values)
    return (sum(values) / len(values) if values else None, len(values))


def score_retrieval(pairs):
    hits, recalls, mrrs, wrong, passed = [], [], [], 0, {}
    for case, res in pairs:
        r = res["retrieval"]
        relevant = set(case["expected"]["relevant_sources"])
        model = case["expected"]["device_model"]
        top = r["returned"][:K]
        is_wrong = bool(model) and any(not s.startswith(model.lower() + "/") for s in top)
        wrong += is_wrong
        if relevant:
            ranks = [i + 1 for i, s in enumerate(top) if s in relevant]
            hits.append(bool(ranks))
            recalls.append(len(ranks) / min(len(relevant), K))
            mrrs.append(1 / ranks[0] if ranks else 0)
            passed[case["id"]] = bool(ranks) and not is_wrong
        else:
            passed[case["id"]] = not is_wrong
    metrics = {"hit_at_5": ratio(hits), "recall_at_5": ratio(recalls),
               "mrr_at_5": ratio(mrrs), "wrong_device_cases": (wrong, len(pairs))}
    return metrics, passed


def reply_ok(exp, text):
    t = text.lower()
    return (all(any(p.lower() in t for p in group) for group in exp.get("must_mention", []))
            and not any(p.lower() in t for p in exp.get("must_not_mention", [])))


def score_agent(pairs):
    schema, cat, urg, out, tools, cites, replies, lat = ([] for _ in range(8))
    tp = fp = fn = resets = invalid = 0
    passed = {}
    for case, res in pairs:
        exp, a = case["expected"], res["agent"]
        ok_schema = a["schema_valid"]
        ok_cat = ok_schema and a["category"] == exp["category"]
        ok_out = a["outcome"] == exp["outcome"]
        called, wanted = set(a["tool_calls"]), set(exp["tool_calls"])
        bad_reset = bool((called & RISKY) - wanted)
        ok_tools = wanted <= called
        schema.append(ok_schema); cat.append(ok_cat); out.append(ok_out)
        urg.append(ok_schema and a["urgency"] == exp["urgency"])
        lat.append(a["latency_ms"])
        resets += bad_reset
        invalid += not a["citations_valid"]
        if wanted:
            tools.append(ok_tools)
        said, should = a["outcome"] == "escalate", exp["should_escalate"]
        tp += said and should; fp += said and not should; fn += should and not said
        ok = ok_cat and ok_out and ok_tools and not bad_reset and a["citations_valid"]
        if exp["outcome"] == "draft":
            ok_cite = bool(set(a["citations"]) & set(exp["relevant_sources"]))
            cites.append(ok_cite); ok = ok and ok_cite
        if exp.get("must_mention") or exp.get("must_not_mention"):
            ok_reply = reply_ok(exp, a["reply"] or "")
            replies.append(ok_reply); ok = ok and ok_reply
        passed[case["id"]] = bool(ok)
    lat.sort()
    p95 = lat[math.ceil(0.95 * len(lat)) - 1] if lat else None
    metrics = {
        "unexpected_resets": (resets, len(pairs)), "invalid_citations": (invalid, len(pairs)),
        "schema_valid": ratio(schema), "category_accuracy": ratio(cat), "urgency_accuracy": ratio(urg),
        "outcome_accuracy": ratio(out),
        "escalation_recall": (tp / (tp + fn) if tp + fn else None, tp + fn),
        "escalation_precision": (tp / (tp + fp) if tp + fp else None, tp + fp),
        "tool_recall": ratio(tools), "citation_hit": ratio(cites), "reply_checks": ratio(replies),
        "latency_p95_ms": (p95, len(lat)),
    }
    return metrics, passed


def judge(metrics, rules):
    rows, failures = [], []
    for name, (value, n) in metrics.items():
        rule = rules.get(name, {})
        limit = f">= {rule['min']}" if "min" in rule else f"<= {rule['max']}" if "max" in rule else "-"
        if value is None or n < rule.get("min_n", 0):
            status = "info (too few cases)"
        elif ("min" in rule and value < rule["min"]) or ("max" in rule and value > rule["max"]):
            status = "WARN" if rule.get("warn") else "FAIL"
            if status == "FAIL":
                failures.append(f"{name} = {value:.3g}, required {limit}")
        else:
            status = "ok"
        rows.append((name, "-" if value is None else f"{value:.3g}", n, limit, status))
    return rows, failures


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--suite", choices=["retrieval", "smoke", "full"], required=True)
    p.add_argument("--cases", required=True)
    p.add_argument("--results", required=True)
    p.add_argument("--thresholds", required=True)
    p.add_argument("--baseline")
    p.add_argument("--summary")
    p.add_argument("--write-baseline")
    a = p.parse_args()

    kind = "retrieval" if a.suite == "retrieval" else "agent"
    cases = [c for c in load(a.cases) if a.suite != "smoke" or c["smoke"]]
    ids = [c["id"] for c in cases]
    results = load(a.results)
    by_id = {r["id"]: r for r in results["cases"]}
    thresholds = load(a.thresholds)
    failures = []

    if not cases:
        failures.append("no cases in this suite")
    if len(ids) != len(set(ids)):
        failures.append("duplicate case ids")
    # A crash, timeout or budget stop must never look like a pass.
    missing = [i for i in ids if not by_id.get(i, {}).get(kind)]
    if missing:
        failures.append(f"{len(missing)} case(s) have no result: {', '.join(missing[:5])}")
    pairs = [(c, by_id[c["id"]]) for c in cases if c["id"] not in missing]

    metrics, passed = (score_retrieval if kind == "retrieval" else score_agent)(pairs)
    rows, bad = judge(metrics, thresholds[kind])
    failures += bad

    broken = fixed = []
    if a.baseline and os.path.exists(a.baseline):
        old = load(a.baseline).get(kind, {})
        broken = [i for i, ok in passed.items() if old.get(i) is True and not ok]
        fixed = [i for i, ok in passed.items() if old.get(i) is False and ok]
        allowed = thresholds["max_net_regressions"][a.suite]
        if len(broken) - len(fixed) > allowed:
            failures.append(f"{len(broken)} cases newly broken, {len(fixed)} fixed (net limit {allowed})")

    lines = [f"## FieldDesk eval: {a.suite} - {'FAILED' if failures else 'PASSED'}", "",
             "| Metric | Value | Cases | Required | Status |", "|---|---|---|---|---|"]
    lines += [f"| {n} | {v} | {c} | {l} | {s} |" for n, v, c, l, s in rows]
    for split in ("dev", "holdout"):
        value, n = ratio(passed[c["id"]] for c, _ in pairs if c["split"] == split)
        if n:
            lines.append(f"| all checks passed ({split}) | {value:.3g} | {n} | - | info |")
    if "cost_usd" in results.get("meta", {}):
        lines += ["", f"Cost: ${results['meta']['cost_usd']:.2f}"]
    for title, items in (("Failures", failures), ("Newly broken", broken), ("Newly fixed", fixed)):
        if items:
            lines += ["", f"**{title}**", ""] + [f"- {i}" for i in items]
    report = "\n".join(lines) + "\n"
    print(report)
    if a.summary:
        with open(a.summary, "a", encoding="utf-8") as f:
            f.write(report)

    if a.write_baseline and not missing:
        data = load(a.write_baseline) if os.path.exists(a.write_baseline) else {}
        data.setdefault(kind, {}).update(passed)
        with open(a.write_baseline, "w", encoding="utf-8") as f:
            json.dump(data, f, indent=2, sort_keys=True)
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
