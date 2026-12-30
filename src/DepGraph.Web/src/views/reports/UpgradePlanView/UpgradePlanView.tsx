import { useEffect, useState } from "react";
import { getOllama, type OllamaIntegration } from "../../../integrations";
import type { GraphReport } from "../../../model";
import styles from "./UpgradePlanView.module.css";

interface Evidence {
	id: string;
	kind: string;
	content: unknown;
}

interface ContextPreview {
	previewId: string;
	endpoint: string;
	model: string;
	instructions: string;
	contextJson: string;
	requestJson: string;
	evidence: Evidence[];
}

interface PlanItem {
	text: string;
	evidenceIds: string[];
}

interface Plan {
	summary: string;
	findings: PlanItem[];
	steps: PlanItem[];
	unknowns: string[];
}

function isRecord(value: unknown): value is Record<string, unknown> {
	return typeof value === "object" && value !== null && !Array.isArray(value);
}

function isPreview(value: unknown): value is ContextPreview {
	return (
		isRecord(value) &&
		typeof value.previewId === "string" &&
		typeof value.endpoint === "string" &&
		typeof value.model === "string" &&
		typeof value.instructions === "string" &&
		typeof value.contextJson === "string" &&
		typeof value.requestJson === "string" &&
		Array.isArray(value.evidence) &&
		value.evidence.every(
			(item: unknown) =>
				isRecord(item) &&
				typeof item.id === "string" &&
				typeof item.kind === "string" &&
				item.content !== undefined,
		)
	);
}

function isPlan(value: unknown): value is Plan {
	const items = (input: unknown): input is PlanItem[] =>
		Array.isArray(input) &&
		input.every(
			(item: unknown) =>
				isRecord(item) &&
				typeof item.text === "string" &&
				Array.isArray(item.evidenceIds) &&
				item.evidenceIds.every((id: unknown) => typeof id === "string"),
		);
	return (
		isRecord(value) &&
		typeof value.summary === "string" &&
		items(value.findings) &&
		items(value.steps) &&
		Array.isArray(value.unknowns) &&
		value.unknowns.every((item: unknown) => typeof item === "string")
	);
}

async function post(
	path: string,
	token: string,
	body: object,
): Promise<unknown> {
	const response = await fetch(path, {
		method: "POST",
		headers: { "Content-Type": "application/json", "X-DepGraph-Token": token },
		body: JSON.stringify(body),
	});
	if (!response.headers.get("content-type")?.includes("json")) {
		throw new Error(`Local service returned HTTP ${response.status}.`);
	}
	const result: unknown = await response.json();
	if (!response.ok) {
		throw new Error(
			isRecord(result) && typeof result.detail === "string"
				? result.detail
				: `Local service returned HTTP ${response.status}.`,
		);
	}
	return result;
}

export function UpgradePlanView({
	report,
	initialPackageId = "",
	initialTargetVersion = "",
}: {
	report: GraphReport;
	initialPackageId?: string;
	initialTargetVersion?: string;
}) {
	const [packageId, setPackageId] = useState(initialPackageId);
	const [targetVersion, setTargetVersion] = useState(initialTargetVersion);
	const [preview, setPreview] = useState<ContextPreview | null>(null);
	const [readableContext, setReadableContext] = useState("");
	const [omittedEvidence, setOmittedEvidence] = useState(0);
	const [plan, setPlan] = useState<Plan | null>(null);
	const [busy, setBusy] = useState(false);
	const [error, setError] = useState("");
	const [integration, setIntegration] = useState<OllamaIntegration | null>(
		null,
	);
	const [integrationError, setIntegrationError] = useState("");
	const token = document
		.querySelector('meta[name="depgraph-token"]')
		?.getAttribute("content");
	useEffect(() => {
		if (!token) return;
		const controller = new AbortController();
		getOllama(token, controller.signal)
			.then(setIntegration)
			.catch((cause: unknown) => {
				if (!controller.signal.aborted)
					setIntegrationError(
						cause instanceof Error
							? cause.message
							: "Could not load integration.",
					);
			});
		return () => controller.abort();
	}, [token]);

	function reset() {
		setPreview(null);
		setReadableContext("");
		setOmittedEvidence(0);
		setPlan(null);
		setError("");
	}

	async function reviewContext() {
		if (!token) return;
		setBusy(true);
		reset();
		try {
			const result = await post("/api/upgrade-context", token, {
				packageId,
				targetVersion,
			});
			if (!isPreview(result)) throw new Error("Invalid context response.");
			const context: unknown = JSON.parse(result.contextJson);
			if (
				!isRecord(context) ||
				typeof context.omittedEvidenceItems !== "number"
			)
				throw new Error("Invalid context response.");
			setReadableContext(JSON.stringify(context, null, 2));
			setOmittedEvidence(context.omittedEvidenceItems);
			setPreview(result);
		} catch (cause) {
			setError(
				cause instanceof Error ? cause.message : "Context request failed.",
			);
		} finally {
			setBusy(false);
		}
	}

	async function generatePlan() {
		if (!token || !preview) return;
		setBusy(true);
		setError("");
		setPlan(null);
		try {
			const result = await post("/api/upgrade-plan", token, {
				previewId: preview.previewId,
			});
			if (!isPlan(result)) throw new Error("Invalid upgrade plan response.");
			setPlan(result);
		} catch (cause) {
			setError(cause instanceof Error ? cause.message : "Plan request failed.");
		} finally {
			setBusy(false);
		}
	}

	return (
		<section className={styles.report} aria-labelledby="upgrade-title">
			<h2 id="upgrade-title">AI upgrade plan</h2>
			<p>
				Plans are suggestions, not verified compatibility. No files are changed
				and no restore, build or tests are run.
			</p>
			{!token ? (
				<p>
					AI planning requires the local dashboard service. Start it with
					<code> depgraph serve </code> and open its printed address.
				</p>
			) : integrationError ? (
				<p role="alert">{integrationError}</p>
			) : !integration ? (
				<p>Loading AI configuration…</p>
			) : !integration.active ? (
				<p>AI planning is disabled. Configure Ollama in Integrations.</p>
			) : (
				<>
					<p>
						Active model: <code>{integration.active.model}</code> at{" "}
						<code>{integration.active.endpoint}</code>.
					</p>
					<div className={styles.controls}>
						<label htmlFor="upgrade-package">Package</label>
						<select
							id="upgrade-package"
							value={packageId}
							disabled={busy}
							onChange={(event) => {
								setPackageId(event.target.value);
								reset();
							}}
						>
							<option value="">Select a package</option>
							{report.packages.map((item) => (
								<option key={item.packageId} value={item.packageId}>
									{item.packageId}
								</option>
							))}
						</select>
						<label htmlFor="upgrade-version">Target version</label>
						<input
							id="upgrade-version"
							value={targetVersion}
							maxLength={100}
							disabled={busy}
							onChange={(event) => {
								setTargetVersion(event.target.value);
								reset();
							}}
						/>
					</div>
					<button
						type="button"
						disabled={busy || !packageId || !targetVersion.trim()}
						onClick={reviewContext}
					>
						Review context
					</button>
					{error && (
						<p className={styles.error} role="alert">
							{error}
						</p>
					)}
					{preview && (
						<div className={styles.section}>
							<h3>Review context before sending</h3>
							<p>
								The complete request below will be sent to{" "}
								<code>{preview.endpoint}</code> using model{" "}
								<code>{preview.model}</code>. No source files are read for this
								request; paths, advisory details, warnings and symbols may
								contain sensitive text.
							</p>
							<h4>Instructions</h4>
							<pre className={styles.context}>{preview.instructions}</pre>
							<h4>Analysis context</h4>
							{omittedEvidence > 0 && (
								<p className={styles.error}>
									{omittedEvidence} evidence item(s) were omitted to limit the
									request. The plan may be incomplete.
								</p>
							)}
							<pre className={styles.context}>{readableContext}</pre>
							<details>
								<summary>Exact request JSON</summary>
								<pre className={styles.context}>{preview.requestJson}</pre>
							</details>
							<button type="button" disabled={busy} onClick={generatePlan}>
								{busy ? "Generating…" : "Approve and generate plan"}
							</button>
						</div>
					)}
					{plan && preview && (
						<div className={styles.section} aria-live="polite">
							<h3>AI-generated suggestions</h3>
							<p>{plan.summary}</p>
							<h4>Potential implications</h4>
							<PlanItems items={plan.findings} />
							<h4>Suggested steps</h4>
							<PlanItems items={plan.steps} />
							<h4>Unknowns</h4>
							<ul>
								{withKeys(plan.unknowns, (unknown) => unknown).map(
									({ item, key }) => (
										<li key={key}>{item}</li>
									),
								)}
							</ul>
							<h4>Referenced analysis evidence</h4>
							{preview.evidence.map((item) => (
								<details id={`evidence-${item.id}`} key={item.id}>
									<summary>
										{item.id}: {item.kind}
									</summary>
									<pre className={styles.context}>
										{JSON.stringify(item.content, null, 2)}
									</pre>
								</details>
							))}
						</div>
					)}
				</>
			)}
		</section>
	);
}

function PlanItems({ items }: { items: PlanItem[] }) {
	if (items.length === 0) return <p>None suggested.</p>;
	return (
		<ol>
			{withKeys(items, (item) => JSON.stringify(item)).map(({ item, key }) => (
				<li key={key}>
					{item.text}{" "}
					{item.evidenceIds.length === 0 && <small>(No evidence cited)</small>}
					{Array.from(new Set(item.evidenceIds)).map((id) => (
						<a
							key={id}
							href={`#evidence-${id}`}
							onClick={() =>
								document
									.getElementById(`evidence-${id}`)
									?.setAttribute("open", "")
							}
						>
							[{id}]{" "}
						</a>
					))}
				</li>
			))}
		</ol>
	);
}

function withKeys<T>(items: T[], identity: (item: T) => string) {
	const counts = new Map<string, number>();
	return items.map((item) => {
		const value = identity(item);
		const occurrence = counts.get(value) ?? 0;
		counts.set(value, occurrence + 1);
		return { item, key: `${value}:${occurrence}` };
	});
}
