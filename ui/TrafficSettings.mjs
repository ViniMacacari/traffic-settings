/*!
 * Cities: Skylines II UI Module
 *
 * Id: TrafficSettings
 * Author: TrafficSettings
 * Version: 0.6.1
 * Dependencies:
 */
const { createElement: h, useState } = window.React;
const { bindValue, trigger, useValue } = window["cs2/api"];
const { Button, Portal } = window["cs2/ui"];
const state = bindValue("TrafficSettings", "state", "{}");
const send = command => trigger("TrafficSettings", "command", command);
const position = ([x, y]) => ({ left: x + "%", top: y + "%" });
const labels = {
    stop: "Pare", yield: "Dê preferência", first: "Prioritária",
    normal: "Normal", mixed: "Regras mistas"
};

function sign(rule) {
    const text = { stop: "PARE", normal: "–", mixed: "?" };
    return h("div", { className: "ts-sign ts-" + rule },
        h("div", { className: "ts-face" }, text[rule]));
}

function Palette({ lane, close }) {
    const [x, y] = lane.point;
    const style = position([x, y]);
    style.transform = "translate(" + (x > 50 ? "-231rem" : "28rem")
        + ", " + (y < 24 ? "0%" : y > 76 ? "-100%" : "-50%") + ")";
    return h("div", { className: "ts-palette", style },
        h("div", { className: "ts-head" }, "Prioridade da faixa",
            h("button", { className: "ts-close", onClick: close }, "×")),
        ["stop", "yield", "first", "normal"].map(id =>
            h("button", {
                key: id, className: "ts-choice" + (lane.rule === id ? " ts-current" : ""),
                onClick: () => {
                    send(id + ":" + lane.id);
                    close();
                }
            }, sign(id), labels[id], lane.rule === id && h("span", null, "✓")))
    );
}

function Overlay({ data }) {
    const [focused, focus] = useState("");
    const visible = data.marks.filter(mark => mark.point);
    const selected = visible.find(mark => mark.kind === "lane" && mark.id === focused);
    return h(Portal, null, h("div", { className: "ts-map" },
        visible.map(mark => {
            const lane = mark.kind === "lane";
            const active = mark.selected || mark === selected;
            return h("button", {
                key: mark.kind + mark.id,
                type: "button",
                className: "ts-marker ts-" + mark.kind + (active ? " ts-source" : "")
                    + (mark.add ? " ts-add" : ""),
                style: position(mark.point),
                title: lane ? labels[mark.rule] : undefined,
                onClick: () => {
                    if (lane) focus(active ? "" : mark.id);
                    else send(mark.kind + ":" + mark.id);
                }
            }, lane ? sign(mark.rule) : mark.label);
        }),
        selected && h(Palette, { lane: selected, close: () => focus("") })
    ));
}

function Toolbar() {
    const data = JSON.parse(useValue(state) || "{}");
    const [open, setOpen] = useState(false);
    function toggleMenu() {
        if (open && data.mode) send("close");
        setOpen(!open);
    }
    function editor(id, label) {
        const active = data.mode === id;
        return h(Button, {
            variant: "flat", type: "button",
            className: "ts-editor" + (active ? " ts-active" : ""),
            onClick: () => send(active ? "close" : id)
        }, label);
    }
    return h("div", { className: "ts-junction" },
        h("button", {
            type: "button", className: "ts-launch" + (open ? " ts-open" : ""),
            title: "Traffic Settings", "aria-label": "Traffic Settings",
            "aria-expanded": open, onClick: toggleMenu
        }, h("img", { src: "Media/Game/Icons/TrafficLights.svg", alt: "" })),
        open && h("div", { className: "ts-guidance" },
            editor("lanes", "Editar ocorrências"),
            editor("priority", "Editar prioridades"),
            data.mode && h("div", { className: "ts-message" }, data.message),
            data.selected && data.mode === "lanes" && h("div", { className: "ts-legend" },
                h("div", { className: "ts-line" }), "Ativa",
                h("div", { className: "ts-dash" }), "Retorno inativo"),
            data.selected && h("div", { className: "ts-actions" },
                h("button", {
                    className: "ts-remove", disabled: !data.hasReturns,
                    onClick: () => send("removeReturns:" + data.nodeId)
                }, "Remover retornos")),
            data.selected && h("div", { className: "ts-actions" },
                h("button", { onClick: () => send("arrows") }, "Atualizar sinalização")),
            data.selected && h("div", { className: "ts-actions" },
                data.hasSource && h("button", { onClick: () => send("clear") }, "Ver todas"),
                h("button", { onClick: () => send("back") }, "Outro cruzamento"))
        ),
        open && data.mode && h(Overlay, { key: data.mode + data.selected, data })
    );
}

export const hasCSS = true;
export default function register(registry) {
    registry.append("GameTopLeft", Toolbar);
}
