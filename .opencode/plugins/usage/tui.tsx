import { Plugin } from "@opencode/plugin/tui"
import { createSignal, For, Show } from "solid-js"

type GoWindow = { percent: number; limited: boolean; resetsAt?: number }
type UsageLimits = {
  workspace?: { name?: string; usageURL?: string }
  go?: { rolling?: GoWindow; weekly?: GoWindow; monthly?: GoWindow }
}

function bar(percent: number): string {
  const filled = Math.max(0, Math.min(10, Math.round(percent / 10)))
  return "\u2588".repeat(filled) + "\u2591".repeat(10 - filled)
}

function resetDate(ms?: number): string {
  if (!ms) return ""
  return new Date(ms).toLocaleDateString(undefined, { day: "2-digit", month: "short" })
}

export default Plugin.define({
  id: "fixedfy.usage",
  setup(context) {
    const theme = context.theme as any
    const fgBase = theme?.text?.base
    const fgDim = theme?.text?.muted ?? theme?.text?.faint ?? fgBase
    // Pasos de tono legibles según modo: en temas oscuros los pasos bajos son claros; en claros, los altos
    const steps =
      (context as any).themeMode === "light"
        ? ["600", "700", "500", "400"]
        : ["300", "400", "500", "200"]
    const hueStep = (hue: any) =>
      steps.map((s) => hue?.[s]).find((v) => typeof v === "string")
    const pick = (...values: any[]) =>
      values.find((v) => typeof v === "string") ?? fgBase
    const fgOk = pick(hueStep(theme?.hue?.green), theme?.diff?.added)
    const fgWarn = pick(
      hueStep(theme?.hue?.yellow),
      hueStep(theme?.hue?.orange),
      theme?.diff?.highlight,
    )
    const fgErr = pick(hueStep(theme?.hue?.red), theme?.diff?.removed)

    const [usage, setUsage] = createSignal<UsageLimits | null>(null)

    async function fetchUsage(): Promise<UsageLimits | null> {
      const client = context.client as any
      const ns = client?.experimental?.usage
      if (typeof ns?.limits !== "function") return null
      for (const arg of [{ location: context.location }, {}]) {
        try {
          const res = await ns.limits(arg)
          const data = res?.data ?? res
          if (data && typeof data === "object") return data as UsageLimits
        } catch {
          // prueba la siguiente forma de llamada
        }
      }
      return null
    }

    async function refresh() {
      setUsage(await fetchUsage())
    }

    void refresh()
    const timer = setInterval(() => void refresh(), 60_000)
    let stopEvent: (() => void) | undefined
    try {
      stopEvent = context.data.on("session.execution.succeeded", () => void refresh())
    } catch {
      stopEvent = undefined
    }

    const color = (w: GoWindow) =>
      w.limited || w.percent >= 90 ? fgErr : w.percent >= 75 ? fgWarn : fgOk

    const rows = () => {
      const go = usage()?.go
      if (!go) return []
      return (["rolling", "weekly", "monthly"] as const)
        .map((key) => ({ key, data: go[key] }))
        .filter(
          (row): row is { key: "rolling" | "weekly" | "monthly"; data: GoWindow } =>
            !!row.data,
        )
    }

    const unregister = context.ui.slot({
      append: "sidebar.content",
      render: () => (
        <box flexDirection="column" paddingTop={1}>
          <text fg={fgDim}>
            {`Usage · Opencode Go${usage()?.workspace?.name ? ` · ${usage()?.workspace?.name}` : ""}`}
          </text>
          <Show when={rows().length > 0} fallback={<text fg={fgDim}> sin datos </text>}>
            <For each={rows()}>
              {(row) => (
                <text fg={color(row.data)}>
                  {` ${row.key.padEnd(8)}${bar(row.data.percent)} ${String(row.data.percent).padStart(3)}%${
                    row.data.limited ? " LIMITED" : ""
                  }  ${resetDate(row.data.resetsAt)}`}
                </text>
              )}
            </For>
          </Show>
        </box>
      ),
    })

    return () => {
      clearInterval(timer)
      stopEvent?.()
      unregister?.()
    }
  },
})
