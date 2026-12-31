import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import App from "./App";
import { startTheme } from "./theme";
import "./tailwind.css";

// Antes de pintar: con el último tema conocido, la pantalla no abre en claro para luego oscurecerse.
startTheme();

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
