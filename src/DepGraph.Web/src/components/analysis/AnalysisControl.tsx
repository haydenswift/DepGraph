import { type ReactNode, useEffect, useRef, useState } from "react";
import styles from "./AnalysisControl.module.css";

interface AnalysisStatus {
	status: "idle" | "running" | "completed" | "failed";
	progress: string[];
	error: string | null;
}

function isStatus(value: unknown): value is AnalysisStatus {
	if (typeof value !== "object" || value === null || Array.isArray(value))
		return false;
	const status = value as Record<string, unknown>;
	return (
		(status.status === "idle" ||
			status.status === "running" ||
			status.status === "completed" ||
			status.status === "failed") &&
		Array.isArray(status.progress) &&
		status.progress.every((item: unknown) => typeof item === "string") &&
		(status.error === null || typeof status.error === "string")
	);
}

export default function AnalysisControl({ children }: { children: ReactNode }) {
	const token = document
		.querySelector('meta[name="depgraph-token"]')
		?.getAttribute("content");
	const analyzed =
		document
			.querySelector('meta[name="depgraph-analyzed"]')
			?.getAttribute("content") === "true";
	const [status, setStatus] = useState<AnalysisStatus | null>(null);
	const [error, setError] = useState("");
	const [starting, setStarting] = useState(false);
	const sawRunning = useRef(false);

	useEffect(() => {
		if (!token) return;
		let active = true;
		let timer: ReturnType<typeof setTimeout>;
		async function poll(apiToken: string) {
			let delay = 5000;
			try {
				const response = await fetch("/api/analysis", {
					headers: { "X-DepGraph-Token": apiToken },
				});
				if (!response.ok)
					throw new Error(`Analysis status returned HTTP ${response.status}.`);
				const value: unknown = await response.json();
				if (!isStatus(value)) throw new Error("Invalid analysis status.");
				if (!active) return;
				if (value.status === "running") {
					sawRunning.current = true;
					delay = 1000;
				}
				if (value.status === "completed" && sawRunning.current) {
					window.location.reload();
					return;
				}
				if (value.status === "failed") sawRunning.current = false;
				setStatus(value);
				setError("");
			} catch (cause) {
				if (active)
					setError(
						cause instanceof Error ? cause.message : "Analysis status failed.",
					);
			}
			if (active) timer = setTimeout(() => void poll(apiToken), delay);
		}
		void poll(token);
		return () => {
			active = false;
			clearTimeout(timer);
		};
	}, [token]);

	async function start() {
		if (!token) return;
		setStarting(true);
		setError("");
		try {
			const response = await fetch("/api/analysis", {
				method: "POST",
				headers: { "X-DepGraph-Token": token },
			});
			const value: unknown = await response.json();
			if (response.status === 409 && isStatus(value)) {
				sawRunning.current = true;
				setStatus(value);
				return;
			}
			if (!response.ok)
				throw new Error(`Starting analysis returned HTTP ${response.status}.`);
			if (!isStatus(value)) throw new Error("Invalid analysis status.");
			sawRunning.current = true;
			if (value.status === "completed") window.location.reload();
			else setStatus(value);
		} catch (cause) {
			setError(
				cause instanceof Error ? cause.message : "Analysis could not start.",
			);
		} finally {
			setStarting(false);
		}
	}

	return (
		<section className={styles.analysis} aria-label="Repository analysis">
			<header className={styles.header}>
				{children}
				{token && (
					<button
						type="button"
						disabled={
							starting || status === null || status.status === "running"
						}
						onClick={start}
					>
						{status?.status === "running"
							? "Analyzing…"
							: analyzed
								? "Run analysis again"
								: "Run analysis"}
					</button>
				)}
			</header>
			{token ? (
				<>
					{!analyzed && (
						<p>No analysis yet. Run analysis to populate the dashboard.</p>
					)}
					<p>
						Analysis runs restore and updates repository knowledge and reports. Only analyze trusted repositories; restore and project loading can
						run build logic.
					</p>
				</>
			) : (
				<p>
					To run analysis, open the local dashboard with{" "}
					<code>depgraph serve</code>.
				</p>
			)}
			{status?.progress.length ? (
				<details className={styles.output}>
					<summary>Analysis output</summary>
					<pre className={styles.progress} aria-live="polite">
						{status.progress.join("\n")}
					</pre>
				</details>
			) : null}
			{status?.error && <p role="alert">{status.error}</p>}
			{error && <p role="alert">{error}</p>}
		</section>
	);
}
