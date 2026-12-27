import { useEffect, useState } from "react";
import { useResizableSidebar } from "../../../components/sidebar/useResizableSidebar";
import {
	activateConnection,
	type ConnectionInput,
	getIntegrations,
	type IntegrationConnection,
	type IntegrationList,
	saveConnection,
	testOllama,
} from "../../../integrations";
import styles from "./IntegrationsView.module.css";

const emptyConnection: ConnectionInput = {
	type: "ollama",
	name: null,
	model: "",
	endpoint: "http://127.0.0.1:11434",
};

function displayName(connection: IntegrationConnection): string {
	return connection.name || `Ollama - ${connection.model}`;
}

export function IntegrationsView() {
	const token = document
		.querySelector('meta[name="depgraph-token"]')
		?.getAttribute("content");
	const [integrations, setIntegrations] = useState<IntegrationList | null>(
		null,
	);
	const [selectedId, setSelectedId] = useState<string | null>(null);
	const [draft, setDraft] = useState<ConnectionInput | null>(null);
	const [dirty, setDirty] = useState(false);
	const [busy, setBusy] = useState(false);
	const [message, setMessage] = useState("");
	const [error, setError] = useState("");
	const sidebar = useResizableSidebar({
		enabled: !!token && draft !== null,
		initialWidth: 390,
		label: "Resize connection settings",
		controls: "connection-settings",
	});

	useEffect(() => {
		if (!token) return;
		const controller = new AbortController();
		getIntegrations(token, controller.signal)
			.then(setIntegrations)
			.catch((cause: unknown) => {
				if (!controller.signal.aborted)
					setError(
						cause instanceof Error ? cause.message : "Could not load settings.",
					);
			});
		return () => controller.abort();
	}, [token]);

	function canLeave() {
		return !dirty || window.confirm("Discard unsaved connection changes?");
	}

	async function select(connection: IntegrationConnection) {
		if (!token || !integrations || busy || !canLeave()) return;
		setError("");
		setMessage("");
		if (
			integrations.activeId !== connection.id ||
			integrations.commandLineOverride
		) {
			setBusy(true);
			try {
				setIntegrations(await activateConnection(token, connection.id));
			} catch (cause) {
				setError(
					cause instanceof Error
						? cause.message
						: "Could not activate connection.",
				);
				return;
			} finally {
				setBusy(false);
			}
		}
		setSelectedId(connection.id);
		setDraft({
			type: connection.type,
			name: connection.name,
			model: connection.model,
			endpoint: connection.endpoint,
		});
		setDirty(false);
	}

	function create() {
		if (busy || !canLeave()) return;
		setSelectedId(null);
		setDraft({ ...emptyConnection });
		setDirty(false);
		setError("");
		setMessage("");
	}

	async function save() {
		if (!token || !draft) return;
		setBusy(true);
		setError("");
		setMessage("");
		try {
			const saved = await saveConnection(token, draft, selectedId ?? undefined);
			setSelectedId(saved.id);
			setDraft({
				type: saved.type,
				name: saved.name,
				model: saved.model,
				endpoint: saved.endpoint,
			});
			setDirty(false);
			setIntegrations(await getIntegrations(token));
			setMessage("Connection saved.");
		} catch (cause) {
			setError(
				cause instanceof Error ? cause.message : "Could not save settings.",
			);
		} finally {
			setBusy(false);
		}
	}

	async function test() {
		if (!token || !draft) return;
		setBusy(true);
		setError("");
		setMessage("");
		try {
			const result = await testOllama(token, {
				enabled: true,
				model: draft.model,
				endpoint: draft.endpoint,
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

	async function disable() {
		if (!token || busy || !canLeave()) return;
		setBusy(true);
		setError("");
		setMessage("");
		try {
			setIntegrations(await activateConnection(token, null));
			setDraft(null);
			setSelectedId(null);
			setDirty(false);
			setMessage("AI planning is disabled.");
		} catch (cause) {
			setError(
				cause instanceof Error
					? cause.message
					: "Could not disable integration.",
			);
		} finally {
			setBusy(false);
		}
	}

	return (
		<section
			ref={sidebar.containerRef}
			className={`${styles.integrations} ${draft && token ? styles.resizable : ""}`}
			aria-labelledby="integrations-title"
			style={draft && token ? sidebar.style : undefined}
		>
			<div className={styles.content}>
				<h2 id="integrations-title">Integrations</h2>
				{!token ? (
					<p>
						Integrations require the local dashboard service. Run{" "}
						<code>depgraph serve</code>.
					</p>
				) : (
					<>
						<p>Select a connection to activate and configure it.</p>
						{integrations?.commandLineOverride && (
							<p className={styles.notice}>
								Command-line settings are active for this session:{" "}
								<code>
									{integrations.active?.model ?? "AI planning disabled"}
								</code>
								{integrations.active && (
									<>
										{" "}
										at <code>{integrations.active.endpoint}</code>
									</>
								)}
								. Selecting a saved connection replaces them for this session.
							</p>
						)}
						{integrations && !integrations.active && (
							<p>AI planning is disabled.</p>
						)}
						<div className={styles.grid}>
							{integrations?.connections.map((connection) => {
								const active =
									!integrations.commandLineOverride &&
									integrations.activeId === connection.id;
								return (
									<button
										key={connection.id}
										type="button"
										className={`${styles.card} ${active ? styles.active : ""}`}
										aria-pressed={active}
										disabled={busy}
										onClick={() => void select(connection)}
									>
										<strong>{displayName(connection)}</strong>
										<span>Ollama · {connection.model}</span>
										<small>{active ? "Active" : "Select to activate"}</small>
									</button>
								);
							})}
							<button
								type="button"
								className={styles.addCard}
								disabled={busy || !integrations}
								onClick={create}
							>
								<strong>+ Add connection</strong>
								<span>Ollama</span>
							</button>
						</div>
						{integrations?.active && (
							<button
								type="button"
								disabled={busy}
								onClick={() => void disable()}
							>
								Disable AI planning
							</button>
						)}
						{!draft && message && <p role="status">{message}</p>}
						{!draft && error && (
							<p role="alert" className={styles.error}>
								{error}
							</p>
						)}
					</>
				)}
			</div>
			{sidebar.divider}
			{token && draft && (
				<aside
					id="connection-settings"
					className={styles.sidebar}
					aria-label="Connection settings"
				>
					<div className={styles.sidebarHeader}>
						<h3>
							{selectedId ? "Connection settings" : "New Ollama connection"}
						</h3>
						<button
							type="button"
							disabled={busy}
							aria-label="Close connection settings"
							onClick={() => {
								if (!canLeave()) return;
								setDraft(null);
								setDirty(false);
							}}
						>
							×
						</button>
					</div>
					<p>
						Configure a local Ollama server. Testing sends no analysis data and
						does not run inference.
					</p>
					<div className={styles.fields}>
						<label htmlFor="connection-name">Connection name (optional)</label>
						<input
							id="connection-name"
							maxLength={200}
							value={draft.name ?? ""}
							placeholder={
								draft.model.trim()
									? `Ollama - ${draft.model.trim()}`
									: "Ollama - model"
							}
							disabled={busy}
							onChange={(event) => {
								setDraft({ ...draft, name: event.target.value });
								setDirty(true);
								setMessage("");
							}}
						/>
						<label htmlFor="ollama-endpoint">Endpoint</label>
						<input
							id="ollama-endpoint"
							type="url"
							maxLength={2048}
							value={draft.endpoint}
							disabled={busy}
							onChange={(event) => {
								setDraft({ ...draft, endpoint: event.target.value });
								setDirty(true);
								setMessage("");
							}}
						/>
						<label htmlFor="ollama-model">Model</label>
						<input
							id="ollama-model"
							maxLength={200}
							value={draft.model}
							placeholder="e.g. deepseek-r1"
							disabled={busy}
							onChange={(event) => {
								setDraft({ ...draft, model: event.target.value });
								setDirty(true);
								setMessage("");
							}}
						/>
					</div>
					<div className={styles.actions}>
						<button
							type="button"
							disabled={busy || !draft.model.trim() || !draft.endpoint.trim()}
							onClick={() => void test()}
						>
							Test connection
						</button>
						<button
							type="button"
							disabled={busy || !draft.model.trim() || !draft.endpoint.trim()}
							onClick={() => void save()}
						>
							{selectedId ? "Save changes" : "Save and activate"}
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
				</aside>
			)}
		</section>
	);
}
