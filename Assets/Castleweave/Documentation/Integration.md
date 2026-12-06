# Castleweave · presentación modular

Abre Scenes/CW_ModularShowcase.unity para el castillo compacto construido a partir del JSON. Los grupos legacy están separados, a izquierda y derecha del diorama si se navega con Scene View. Scenes/CW_AssetValidation.unity contiene el kit completo en el centro, los cuatro giros y el arco al este, y las pilas al oeste.

Data/Catalog/CW_Catalog.asset referencia 32 prefabs URP. CWComposition.Read visualiza las matrices sin convertirlas a estados de aprendizaje. CastleLegacyVisualAdapter.Build acepta el mapa confirmado o un preview y devuelve piezas y diagnósticos. Usa paso horizontal de 4 m y vertical de 3 m con CWMetricGrid.

Cuando una muralla legacy carece de puertos compatibles, el adaptador omite su visual y emite un diagnóstico. Las piezas que reciben otra estructura encima usan un mesh de presentación compartido sin almenas altas. El foso legacy conserva su representación provisional. Las matrices y las escenas del kit se mantienen independientes del ejemplo de entrenamiento histórico.

En Tools > Castleweave > Asset Integration hay acciones explícitas para configurar y validar el lote piloto, y para construir recursos y escenas faltantes. Las escenas, materiales y prefabs existentes se reutilizan.
