import { createRoot } from "react-dom/client";
import { App } from "./App";
import type { GraphReport } from "./model";
import "./style.css";

const container = document.getElementById("root");
const data = document.getElementById("depgraph-data");
if (!container || !data?.textContent)
	throw new Error("Report data or application container is missing.");

const report: GraphReport = JSON.parse(data.textContent);
createRoot(container).render(<App report={report} />);
