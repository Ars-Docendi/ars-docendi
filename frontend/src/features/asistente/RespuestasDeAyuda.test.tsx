import { describe, it, expect, vi, beforeEach, afterEach } from "vitest";
import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useLocation } from "react-router-dom";

import { Conversacion } from "./components/Conversacion";
import { LanzadorAsistente } from "./components/LanzadorAsistente";
import { Mensaje } from "./components/Mensaje";
import * as api from "./api/asistenteApi";
import { CAPACIDADES, montar, respuesta } from "./test/soporte";
import { PanelDePrueba } from "./test/PanelDePrueba";
import type {
  ArticuloDeAyuda,
  AyudaDelTurno,
  RespuestaDelAsistente,
  TurnoDeLaConversacion,
} from "./types";

// ============================================================
// Help answers in the assistant (asistente-centro-de-ayuda): the list, its card and links, the
// exit, the miss and «Más detalle». The API is mocked at the HTTP-client boundary the feature
// already uses (`api/asistenteApi`).
// ============================================================

beforeEach(() => {
  vi.spyOn(api, "obtenerCapacidades").mockResolvedValue(CAPACIDADES);
});

afterEach(() => {
  vi.restoreAllMocks();
});

/** A turn that does not call the model is held back a moment (`esperaPareja`). */
const TOPE_DE_ESPERA_PAREJA = { timeout: 4000 };
const TIMEOUT_DEL_TEST = 15_000;

const CV: ArticuloDeAyuda = {
  id: "mi-portal/subir-tu-cv",
  titulo: "Subir tu CV",
  modulo: "Mi portal",
  ancla: "paso-1",
};
const CONTACTO: ArticuloDeAyuda = {
  id: "mi-portal/completar-datos-de-contacto",
  titulo: "Completar datos de contacto",
  modulo: "Mi portal",
  ancla: null,
};
const TAREA: ArticuloDeAyuda = {
  id: "tareas/crear-una-tarea",
  titulo: "Crear una tarea",
  modulo: "Tareas",
  ancla: "preguntas-frecuentes",
};

const TEXTO_DE_LA_LISTA =
  "Encontré 3 artículos del Centro de ayuda que pueden servirte.\n\n«Subir tu CV» — Mi portal\n1. Abrí la sección de CV";

function ayuda(parcial: Partial<AyudaDelTurno>): AyudaDelTurno {
  return {
    resultado: "articulos",
    articulos: [CV, CONTACTO, TAREA],
    textoDelArticulo: null,
    enlaceAlCentro: false,
    ...parcial,
  };
}

function lista(parcial: Partial<RespuestaDelAsistente> = {}): RespuestaDelAsistente {
  return respuesta({
    respuesta: TEXTO_DE_LA_LISTA,
    ayuda: ayuda({}),
    metricas: { llamadasAlModelo: 0 },
    cupoRestante: 10,
    claveDeRetroalimentacion: "token",
    ...parcial,
  });
}

const FALLO = "No encontré un artículo de ayuda sobre eso";

function Ubicacion() {
  const ubicacion = useLocation();
  return <p data-testid="ubicacion">{ubicacion.pathname + ubicacion.hash}</p>;
}

function montarMensaje(
  parcial: Partial<RespuestaDelAsistente>,
  props: Partial<React.ComponentProps<typeof Mensaje>> = {},
) {
  const alAyudar = vi.fn();
  const turno: TurnoDeLaConversacion = {
    id: "t-1",
    pregunta: "¿cómo subo mi CV?",
    respuesta: lista(parcial),
  };
  montar(
    <>
      <ul>
        <Mensaje
          turno={turno}
          onElegir={() => {}}
          onAyuda={alAyudar}
          onReintentar={() => {}}
          enVuelo={false}
          esUltimo
          {...props}
        />
      </ul>
      <Ubicacion />
    </>,
  );
  return alAyudar;
}

describe("La lista de artículos", () => {
  it("muestra el primero como ficha y los otros dos como enlaces, sin chips ni sugerencias", () => {
    montarMensaje({});

    // The text the server built is shown as is.
    expect(screen.getByText(/Encontré 3 artículos/)).toBeInTheDocument();

    const ficha = screen.getByText("Artículo de ayuda").closest("article")!;
    expect(within(ficha).getByText("Subir tu CV")).toBeInTheDocument();
    expect(within(ficha).getByText("Mi portal")).toBeInTheDocument();
    expect(within(ficha).getByRole("link", { name: /Abrir artículo/ })).toHaveAttribute(
      "data-vinculo-del-asistente",
    );

    // The other two: title as a link, module next to it.
    expect(screen.getByRole("link", { name: "Completar datos de contacto" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Crear una tarea" })).toBeInTheDocument();
    expect(screen.getByText(/· Tareas/)).toBeInTheDocument();

    // The list is an answer, not a suggestion.
    expect(document.querySelector(".adoc-asistente-chip")).toBeNull();
    expect(screen.queryByText("Elegí una para continuar:")).toBeNull();
  });

  it("cada enlace lleva a su artículo con la ancla del mejor fragmento", async () => {
    const user = userEvent.setup();
    montarMensaje({});

    expect(screen.getByRole("link", { name: /Abrir artículo/ })).toHaveAttribute(
      "href",
      "/ayuda/mi-portal/subir-tu-cv#paso-1",
    );
    expect(screen.getByRole("link", { name: "Completar datos de contacto" })).toHaveAttribute(
      "href",
      "/ayuda/mi-portal/completar-datos-de-contacto",
    );

    await user.click(screen.getByRole("link", { name: "Crear una tarea" }));
    expect(screen.getByTestId("ubicacion")).toHaveTextContent(
      "/ayuda/tareas/crear-una-tarea#preguntas-frecuentes",
    );
  });

  it("un id que no es «<módulo>/<artículo>» no se pinta como enlace", () => {
    montarMensaje({
      ayuda: ayuda({
        articulos: [
          { ...CV, id: "../admin" },
          { ...CONTACTO, id: "a/b/c" },
        ],
      }),
    });

    expect(screen.queryByRole("link")).toBeNull();
  });
});

describe("Abrir un artículo desde el modal", () => {
  it(
    "cierra el asistente, abre el Centro de ayuda y «Volver a la conversación» reabre el hilo",
    async () => {
      const user = userEvent.setup();
      vi.spyOn(api, "consultar").mockResolvedValue(lista());
      montar(
        <>
          <LanzadorAsistente />
          <Ubicacion />
        </>,
      );

      await user.click(await screen.findByRole("button", { name: "Preguntar" }));
      await user.type(await screen.findByLabelText("Tu pregunta"), "¿cómo subo mi CV?{Enter}");

      await user.click(
        await screen.findByRole("link", { name: "Crear una tarea" }, TOPE_DE_ESPERA_PAREJA),
      );

      await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
      expect(screen.getByTestId("ubicacion")).toHaveTextContent("/ayuda/tareas/crear-una-tarea");

      await user.click(await screen.findByRole("button", { name: "Volver a la conversación" }));

      expect(await screen.findByText(/Encontré 3 artículos/)).toBeInTheDocument();
      expect(screen.getByRole("link", { name: "Crear una tarea" })).toBeInTheDocument();
    },
    TIMEOUT_DEL_TEST,
  );
});

describe("«Más detalle»", () => {
  it("se ofrece en cada artículo y manda sólo el elegido", async () => {
    const user = userEvent.setup();
    const alAyudar = montarMensaje({});

    expect(screen.getAllByRole("button", { name: /^Más detalle: / })).toHaveLength(3);

    await user.click(screen.getByRole("button", { name: "Más detalle: Crear una tarea" }));

    expect(alAyudar).toHaveBeenCalledTimes(1);
    expect(alAyudar).toHaveBeenCalledWith(
      { accion: "mas_detalle", articulo: "tareas/crear-una-tarea" },
      "Más detalle: Crear una tarea",
    );
  });

  it("no se ofrece sin cupo ni con el asistente bloqueado, y «Ninguno me sirve» sí", () => {
    montarMensaje({ cupoRestante: 0 });
    expect(screen.queryByRole("button", { name: /^Más detalle/ })).toBeNull();
    expect(screen.getByRole("button", { name: "Ninguno me sirve" })).toBeEnabled();
  });

  it("no se ofrece con el asistente bloqueado", () => {
    montarMensaje({}, { bloqueado: true });
    expect(screen.queryByRole("button", { name: /^Más detalle/ })).toBeNull();
    expect(screen.getByRole("button", { name: "Ninguno me sirve" })).toBeEnabled();
  });

  it("se deshabilita mientras hay un turno en vuelo", () => {
    montarMensaje({}, { enVuelo: true });

    for (const boton of screen.getAllByRole("button", { name: /^Más detalle: / })) {
      expect(boton).toBeDisabled();
    }
    expect(screen.getByRole("button", { name: "Ninguno me sirve" })).toBeDisabled();
  });

  it("no se ofrece en un turno que no es una lista", () => {
    montarMensaje({
      respuesta: "Hay 4 docentes.",
      ayuda: null,
      metricas: { llamadasAlModelo: 2 },
    });

    expect(screen.queryByRole("button", { name: /^Más detalle/ })).toBeNull();
    expect(screen.queryByRole("button", { name: "Ninguno me sirve" })).toBeNull();
  });

  it(
    "de punta a punta manda la acción por el envío del panel y muestra el texto, la prosa rotulada y la ficha",
    async () => {
      const user = userEvent.setup();
      const consultar = vi
        .spyOn(api, "consultar")
        .mockResolvedValueOnce(lista())
        .mockResolvedValueOnce(
          respuesta({
            respuesta: "Seguí el Paso 1: ubicá la sección CV.",
            ayuda: ayuda({
              resultado: "detalle",
              articulos: [CV],
              textoDelArticulo: "1. Ubicá la sección CV\nEntrá a Mi portal.",
            }),
            metricas: { llamadasAlModelo: 1 },
            claveDeRetroalimentacion: "token",
          }),
        );
      montar(<PanelDePrueba />);

      await user.type(await screen.findByLabelText("Tu pregunta"), "¿cómo subo mi CV?{Enter}");
      await user.click(
        await screen.findByRole(
          "button",
          { name: "Más detalle: Completar datos de contacto" },
          TOPE_DE_ESPERA_PAREJA,
        ),
      );

      const texto = await screen.findByText(/Entrá a Mi portal\./);
      const rotulo = screen.getByText("Redactado por el modelo");
      const prosa = screen.getByText("Seguí el Paso 1: ubicá la sección CV.");
      // The list's own card is still above, in the earlier turn: the detail's is the last one.
      const ficha = screen.getAllByText("Artículo de ayuda").at(-1)!;

      // Verbatim text first, then the label with the prose, then the card.
      const antes = (a: Node, b: Node) =>
        Boolean(a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING);
      expect(antes(texto, rotulo)).toBe(true);
      expect(antes(rotulo, prosa)).toBe(true);
      expect(antes(prosa, ficha)).toBe(true);

      const [pedido] = consultar.mock.calls[1];
      expect(pedido.mensaje).toBe("Más detalle: Completar datos de contacto");
      expect(pedido.ayuda).toEqual({
        accion: "mas_detalle",
        articulo: "mi-portal/completar-datos-de-contacto",
      });
      expect(pedido.reemplaza).toBeUndefined();
      expect(pedido.referencias).toBeUndefined();
      // Same thread as the list.
      expect(pedido.hilo).toBe(lista().hilo);

      // The turn born from a button is not a question: it cannot be repeated as free text.
      expect(screen.queryByRole("button", { name: "Repetir consulta" })).toBeNull();
      // The detail is not a list: it adds no offers. The list above keeps its three, because
      // the backend does not consume it and another article of the same list can be asked.
      const turnos = within(screen.getByRole("log")).getAllByRole("listitem");
      expect(within(turnos.at(-1)!).queryByRole("button", { name: /^Más detalle/ })).toBeNull();
      expect(screen.getAllByRole("button", { name: /^Más detalle: / })).toHaveLength(3);
    },
    TIMEOUT_DEL_TEST,
  );

  it("un artículo que no responde muestra la frase fija con la ficha y el texto, sin rótulo ni prosa", () => {
    montarMensaje({
      estado: "no_contestable",
      respuesta: "Este artículo no responde esa pregunta.",
      ayuda: ayuda({
        resultado: "detalle_sin_respuesta",
        articulos: [CV],
        textoDelArticulo: "1. Ubicá la sección CV",
      }),
      claveDeRetroalimentacion: null,
    });

    expect(screen.getByText("Este artículo no responde esa pregunta.")).toBeInTheDocument();
    expect(screen.getByText("1. Ubicá la sección CV")).toBeInTheDocument();
    expect(screen.getByText("Artículo de ayuda")).toBeInTheDocument();
    expect(screen.queryByText("Redactado por el modelo")).toBeNull();
    expect(screen.queryByRole("button", { name: /^Más detalle/ })).toBeNull();
  });
});

describe("«Ninguno me sirve» y el fallo", () => {
  it("manda la acción sin artículo", async () => {
    const user = userEvent.setup();
    const alAyudar = montarMensaje({});

    await user.click(screen.getByRole("button", { name: "Ninguno me sirve" }));

    expect(alAyudar).toHaveBeenCalledWith({ accion: "ninguno_me_sirve" }, "Ninguno me sirve");
  });

  it(
    "de punta a punta termina con el texto fijo y el enlace a la portada del Centro de ayuda",
    async () => {
      const user = userEvent.setup();
      const consultar = vi
        .spyOn(api, "consultar")
        .mockResolvedValueOnce(lista())
        .mockResolvedValueOnce(
          respuesta({
            estado: "no_contestable",
            respuesta: FALLO,
            ayuda: ayuda({ resultado: "descartada", articulos: [], enlaceAlCentro: true }),
            metricas: { llamadasAlModelo: 0 },
          }),
        );
      montar(<PanelDePrueba />);

      await user.type(await screen.findByLabelText("Tu pregunta"), "¿cómo subo mi CV?{Enter}");
      await user.click(
        await screen.findByRole("button", { name: "Ninguno me sirve" }, TOPE_DE_ESPERA_PAREJA),
      );

      expect(await screen.findByText(FALLO, undefined, TOPE_DE_ESPERA_PAREJA)).toBeInTheDocument();
      expect(consultar.mock.calls[1][0].ayuda).toEqual({ accion: "ninguno_me_sirve" });

      // Only the text and the Help Center home: the list's own buttons and links are gone from the
      // newest turn, and the older list no longer offers anything.
      expect(screen.getByRole("link", { name: "Ir al Centro de ayuda" })).toHaveAttribute(
        "href",
        "/ayuda",
      );
      expect(screen.queryByRole("button", { name: "Ninguno me sirve" })).toBeNull();
      expect(screen.queryByRole("button", { name: /^Más detalle/ })).toBeNull();
    },
    TIMEOUT_DEL_TEST,
  );

  it(
    "«Ninguno me sirve» devuelve la respuesta de datos de la misma pregunta y la lista deja de ofrecer botones",
    async () => {
      const user = userEvent.setup();
      const consultar = vi
        .spyOn(api, "consultar")
        .mockResolvedValueOnce(lista())
        .mockResolvedValueOnce(respuesta({ respuesta: "Hay 4 docentes con designación vigente." }));
      montar(<PanelDePrueba />);

      await user.type(
        await screen.findByLabelText("Tu pregunta"),
        "¿cómo están los docentes?{Enter}",
      );
      await user.click(
        await screen.findByRole("button", { name: "Ninguno me sirve" }, TOPE_DE_ESPERA_PAREJA),
      );

      expect(
        await screen.findByText(
          "Hay 4 docentes con designación vigente.",
          undefined,
          TOPE_DE_ESPERA_PAREJA,
        ),
      ).toBeInTheDocument();
      expect(consultar.mock.calls[1][0].ayuda).toEqual({ accion: "ninguno_me_sirve" });
      expect(screen.queryByRole("button", { name: "Ninguno me sirve" })).toBeNull();
      expect(screen.queryByRole("button", { name: /^Más detalle/ })).toBeNull();
    },
    TIMEOUT_DEL_TEST,
  );

  it(
    "una pregunta sin artículo ofrece «Buscar en los datos» y devuelve la respuesta de datos",
    async () => {
      const user = userEvent.setup();
      const consultar = vi
        .spyOn(api, "consultar")
        .mockResolvedValueOnce(
          respuesta({
            estado: "no_contestable",
            respuesta: FALLO,
            ayuda: ayuda({ resultado: "sin_articulo", articulos: [], enlaceAlCentro: true }),
            cupoRestante: 10,
            metricas: { llamadasAlModelo: 0 },
          }),
        )
        .mockResolvedValueOnce(respuesta({ respuesta: "Hay 4 docentes con designación vigente." }));
      montar(<PanelDePrueba />);

      await user.type(
        await screen.findByLabelText("Tu pregunta"),
        "¿dónde se dictan las materias?{Enter}",
      );
      await user.click(
        await screen.findByRole("button", { name: "Buscar en los datos" }, TOPE_DE_ESPERA_PAREJA),
      );

      expect(
        await screen.findByText(
          "Hay 4 docentes con designación vigente.",
          undefined,
          TOPE_DE_ESPERA_PAREJA,
        ),
      ).toBeInTheDocument();
      expect(consultar.mock.calls[1][0].ayuda).toEqual({ accion: "ninguno_me_sirve" });
      expect(screen.queryByRole("button", { name: "Buscar en los datos" })).toBeNull();
    },
    TIMEOUT_DEL_TEST,
  );

  it("sin cupo una pregunta sin artículo no ofrece buscar en los datos", () => {
    montarMensaje({
      estado: "no_contestable",
      respuesta: FALLO,
      ayuda: ayuda({ resultado: "sin_articulo", articulos: [], enlaceAlCentro: true }),
      cupoRestante: 0,
      claveDeRetroalimentacion: null,
    });

    expect(screen.queryByRole("button", { name: "Buscar en los datos" })).toBeNull();
  });

  it.each(["sin_articulo", "descartada", "detalle_no_disponible"] as const)(
    "%s muestra el texto y un único enlace a la portada, nunca a un artículo",
    (resultado) => {
      montarMensaje({
        estado: "no_contestable",
        respuesta: FALLO,
        ayuda: ayuda({ resultado, articulos: [], enlaceAlCentro: true }),
        claveDeRetroalimentacion: null,
      });

      expect(screen.getByText(FALLO)).toBeInTheDocument();
      const enlaces = screen.getAllByRole("link");
      expect(enlaces).toHaveLength(1);
      expect(enlaces[0]).toHaveTextContent("Ir al Centro de ayuda");
      expect(enlaces[0]).toHaveAttribute("href", "/ayuda");
      expect(enlaces[0]).toHaveAttribute("data-vinculo-del-asistente");
      expect(screen.queryByText("Artículo de ayuda")).toBeNull();
      expect(screen.queryByRole("button", { name: /^Más detalle|^Ninguno me sirve/ })).toBeNull();
    },
  );
});

describe("Una lista que ya no es la del hilo", () => {
  function turnoConLista(id: string, resultado: AyudaDelTurno["resultado"]): TurnoDeLaConversacion {
    return {
      id,
      pregunta: `pregunta ${id}`,
      respuesta: lista({
        ayuda: ayuda(
          resultado === "articulos" ? {} : { resultado, articulos: [], enlaceAlCentro: true },
        ),
      }),
    };
  }

  it("sólo ofrece botones la última lista: una más nueva o un descarte reemplazan la anterior", () => {
    montar(
      <Conversacion
        turnos={[
          turnoConLista("a", "articulos"),
          turnoConLista("b", "articulos"),
          turnoConLista("c", "descartada"),
          turnoConLista("d", "articulos"),
        ]}
        onElegir={() => {}}
        onAyuda={() => {}}
        onReintentar={() => {}}
        enVuelo={false}
      />,
    );

    // Three buttons of the last list only, not twelve.
    expect(screen.getAllByRole("button", { name: /^Más detalle: / })).toHaveLength(3);
    expect(screen.getAllByRole("button", { name: "Ninguno me sirve" })).toHaveLength(1);
  });
});

describe("Un turno restaurado del historial", () => {
  it("muestra la pregunta y el estado, sin ninguna acción de ayuda", () => {
    montar(
      <ul>
        <Mensaje
          turno={{
            id: "t-1",
            pregunta: "¿cómo subo mi CV?",
            historico: { estado: "respondida", sql: null, ocurrioEn: "2026-03-01T15:00:00Z" },
          }}
          onElegir={() => {}}
          onAyuda={() => {}}
          onReintentar={() => {}}
          enVuelo={false}
          esUltimo
        />
      </ul>,
    );

    expect(screen.getByText("¿cómo subo mi CV?")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^Más detalle|^Ninguno me sirve/ })).toBeNull();
  });
});

describe("El «?» del asistente", () => {
  it("explica que las preguntas de cómo se hace algo se responden con artículos de ayuda", async () => {
    const user = userEvent.setup();
    montar(<PanelDePrueba />);

    await user.click(
      await screen.findByRole("button", { name: "Qué puede y qué no puede hacer el asistente" }),
    );

    expect(
      await screen.findByText(/cómo se hace algo en el sistema.*artículos del Centro de ayuda/),
    ).toBeInTheDocument();
  });
});
