# Comprobaciones de integración

La verificación ejecutable reside en ../Scripts/Editor/CWValidation.cs y se activa con Tools > Castleweave > Asset Integration > Build Missing Assets and Scenes. En batch, el método es Castleweave.Editor.CWAssetIntegration.BuildAll. Comprueba prefabs, posiciones, apoyos girados, colisión y malla del arco, matrices y preservación de datos legacy. Ejecuta también los generadores legacy sobre un clon con la semilla de escena.

La ejecución batch sin capturas acepta -nographics. Para capturas, usa un dispositivo gráfico y añade -cw-preview RUTA. Castleweave.Editor.CWAssetIntegration.CaptureValidationOverview repite únicamente la vista del kit desde la escena guardada.
