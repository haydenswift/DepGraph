import { useEffect, useState } from "react";
import {
	getOllama,
	type OllamaIntegration,
	saveOllama,
	testOllama,
} from "../../../integrations";
import styles from "./IntegrationsView.module.css";

export function IntegrationsView() {
	const token = document
		.querySelector('meta[name="depgraph-token"]')
		?.getAttribute("content");
	const [integration, setIntegration] = useState<OllamaIntegration | null>(
		null,
	);
	const [model, setModel] = useState("");
	const [endpoint, setEndpoint] = useState("http://127.0.0.1:11434");
	const [busy, setBusy] = useState(false);
	const [message, setMessage] = useState("");
	const [error, setError] = useState("");

	useEffect(() => {
		if (!token) return;
		const controller = new AbortController();
		getOllama(token, controller.signal)
			.then((value) => {
				setIntegration(value);
				const settings = value.saved ?? value.active;
				if (settings) {
					setModel(settings.model);
					setEndpoint(settings.endpoint);
				}
			})
			.catch((cause: unknown) => {
				if (!controller.signal.aborted)
					setError(
						cause instanceof Error ? cause.message : "Could not load settings.",
					);
			});
		return () => controller.abort();
	}, [token]);

	async function save(enabled: boolean) {
		if (!token) return;
		setBusy(true);
		setError("");
		setMessage("");
		try {
			const previous = integration?.saved ?? integration?.active;
			const value = await saveOllama(
				token,
				!enabled && previous
					? { ...previous, enabled: false }
					: { enabled, model, endpoint },
			);
			setIntegration(value);
			setModel(value.saved?.model ?? model);
			setEndpoint(value.saved?.endpoint ?? endpoint);
			setMessage(
				value.commandLineOverride
					? "Saved. Command-line options continue to override matching settings for this run."
					: enabled
						? "Ollama settings saved and active."
						: "Ollama integration disabled.",
			);
		} catch (cause) {
			setError(
				cause instanceof Error ? cause.message : "Could not save settings.",
			);
		} finally {
			setBusy(false);
		}
	}

	async function test() {
		if (!token) return;
		setBusy(true);
		setError("");
		setMessage("");
		try {
			const result = await testOllama(token, {
				enabled: true,
				model,
				endpoint,
			});
			setMessage(
				result.modelAvailable
					? "Ollama is reachable and the model is installed. Inference was not tested."
					: "Ollama is reachable, but this model was not found. Inference was not tested.",
			);
		} catch (cause) {
			setError(
				cause instanceof Error ? cause.message : "Connection test failed.",
			);
		} finally {
			setBusy(false);
		}
	}

	return (
		<section
			className={styles.integrations}
			aria-labelledby="integrations-title"
		>
			<h2 id="integrations-title">Integrations</h2>
			{!token ? (
				<p>
					Integrations require the local dashboard service. Run{" "}
					<code>depgraph serve</code>.
				</p>
			) : (
				<>
					<h3>Ollama</h3>
					<p>
						Configure a local Ollama server. No analysis data is sent when
						testing the connection.
					</p>
					{integration?.active ? (
						<p>
							Active: <code>{integration.active.model}</code> at{" "}
							<code>{integration.active.endpoint}</code>
						</p>
					) : integration ? (
						<p>AI planning is disabled.</p>
					) : null}
					{integration?.commandLineOverride && (
						<p>Command-line settings override saved settings for this run.</p>
					)}
					<div className={styles.fields}>
						<label htmlFor="ollama-endpoint">Endpoint</label>
						<input
							id="ollama-endpoint"
							type="url"
							maxLength={2048}
							value={endpoint}
							disabled={busy}
							onChange={(event) => {
								setEndpoint(event.target.value);
								setMessage("");
							}}
						/>
						<label htmlFor="ollama-model">Model</label>
						<input
							id="ollama-model"
							maxLength={200}
							value={model}
							placeholder="e.g. qwen2.5-coder:7b"
							disabled={busy}
							onChange={(event) => {
								setModel(event.target.value);
								setMessage("");
							}}
						/>
					</div>
					<div className={styles.actions}>
						<button
							type="button"
							disabled={
								busy || !integration || !model.trim() || !endpoint.trim()
							}
							onClick={test}
						>
							Test connection
						</button>
						<button
							type="button"
							disabled={
								busy || !integration || !model.trim() || !endpoint.trim()
							}
							onClick={() => void save(true)}
						>
							Save and enable
						</button>
						<button
							type="button"
							disabled={
								busy ||
								!(
									integration?.saved?.enabled ||
									(!integration?.saved && integration?.active)
								)
							}
							onClick={() => void save(false)}
						>
							Disable saved integration
						</button>
					</div>
					{message && <p role="status">{message}</p>}
					{error && (
						<p role="alert" className={styles.error}>
							{error}
						</p>
					)}
					<p>
						Settings are stored locally without credentials. Only 127.0.0.1 HTTP
						endpoints are supported.
					</p>
				</>
			)}
		</section>
	);
}
