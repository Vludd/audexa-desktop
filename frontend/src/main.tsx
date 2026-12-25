import React from "react";
import ReactDOM from "react-dom/client";
import { QueryClientProvider } from "@tanstack/react-query";

import App from "./App";
import { queryClient } from "@/lib/queryClient";
import { ThemeProvider } from "@/components/ThemeProvider";
import { AudioSystemProvider } from "@/context/AudioSystemContext";
import AuthGate from "@/components/security/AuthGate";
import audexaIcon from "../../assets/branding/audexa-icon.svg?no-inline";

import "./index.css";

const favicon = document.createElement("link");
favicon.rel = "icon";
favicon.type = "image/svg+xml";
favicon.href = audexaIcon;
document.head.append(favicon);

ReactDOM.createRoot(document.getElementById("root")!).render(
  <React.StrictMode>
    <QueryClientProvider client={queryClient}>
      <ThemeProvider>
        <AuthGate>
          <AudioSystemProvider>
            <App />
          </AudioSystemProvider>
        </AuthGate>
      </ThemeProvider>
    </QueryClientProvider>
  </React.StrictMode>,
);
