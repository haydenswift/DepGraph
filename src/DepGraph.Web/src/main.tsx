import { createRoot } from "react-dom/client";
import { App } from "./App";
import { GraphReportError, parseGraphReport } from "./model";
import "./style.css";

const container = document.getElementById("root");
const data = document.getElementById("depgraph-data");
if (!container) throw new Error("Report application container is missing.");

try {
	if (!data?.textContent)
		throw new GraphReportError(
			"Report data is missing. Generate a new report.",
		);
	const report = parseGraphReport(data.textContent);
	createRoot(container).render(<App report={report} />);
} catch (error) {
	if (!(error instanceof GraphReportError)) throw error;
	container.textContent = `Unable to open report: ${error.message}`;
}
