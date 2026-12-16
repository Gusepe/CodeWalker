# Zone package — version expérimentale 1.5.1

Build du 3 décembre 2026, Windows x64 / .NET Framework 4.8. La build se trouve dans `CodeWalker/bin/ZoneEditor-v1.5.1/CodeWalker.exe`. Conserver tout ce dossier, notamment les DLL, `Shaders`, `icons`, les scripts Python et `CodeWalker.ZoneBlendBuilder.exe`.

## Hiérarchie exportable (1.5.1)

Dans la collection de base, un asset YDR statique utilise un Empty Drawable Sollumz. Les Drawable Models, leurs niveaux intégrés et les lumières sont ses enfants. Le Drawable porte les réglages RageQuit d’archétype et de placement. Les YDR à squelette et les fragments utilisent leur racine native avec armature. Les props gardent ces réglages sur leur mesh unique. Les LOD de zone restent directement dans leur collection. Pour travailler sur les originaux, afficher la collection source puis sélectionner le Drawable.

## Définitions YTYP des meshes (1.5.0)

Le package conserve les définitions des modèles HD dans `archetypes.xml` avec leur provenance jeu ou projet. Les occurrences partagent leur définition source. Blender écrit les dictionnaires, extensions et paramètres dans les objets. Pour les HD découpés, le mesh éditable utilise le repère du modèle source et un nom distinct par découpe. Les LOD fusionnés utilisent leur définition générée.

## Collisions statiques (1.4.8)

Les couches de collision standard, `hi@` et `ma@` proviennent exclusivement des fichiers YBN du monde. Chaque couche est découpée à la limite de la zone et garde la provenance jeu ou projet dans le manifeste. Les collisions embarquées restent attachées à leur modèle GTA. Une zone contenant uniquement des props peut donc produire un YMAP sans YBN. Le repère `[INT]` d’un MLO continue à utiliser son propre YBN local.

Pour remplacer la géométrie de collision d’un package antérieur, il faut réexporter la zone depuis les YBN sources. Reconstruire le `.blend` avec les anciens YBN réimporte leur contenu.

## Topologie HD et placements des props (1.4.6)

Depuis la version 1.4.7, la conversion en mesh Blender sélectionne un seul niveau de détail pour le modèle entier. Cela concerne notamment les fragments dont les os portent des niveaux différents, comme `prop_bikerack_1a`.

Pour conserver le YDR HD complet du bâtiment choisi comme pivot, cocher **Keep pivot building HD mesh whole**. Par défaut, le contour découpe aussi le bâtiment. Les meshes découpés utilisent les arêtes du contour et partagent les indices des sommets d’origine entre faces voisines. Les coutures UV et les normales distinctes sont conservées.

Le mesh Blender d’un prop YFT reprend son état intact et ses pièces physiques visibles. Chaque occurrence reçoit ses flags, ses distances et son niveau de LOD, sa priorité, ses deux valeurs d’occlusion ambiante et sa teinte dans **RageQuit → Placement**. Le GUID réutilisable vaut `0`, le parent `-1` et le nombre d’enfants `0`. La propriété `rq_zone_source_guid` conserve le GUID d’origine. Les extensions de placement du YMAP, y compris les instances de lumière et de scénario, sont conservées sur le prop pour le réexport RageQuit. Les YMAP autonomes détachent les bits de liaison LOD tout en conservant le flag de désactivation des collisions embarquées.

Dans les anciens packages dépourvus de placement source dans le manifeste, le YMAP local fournit les valeurs encore disponibles. Sa reconstruction a pu retirer le bit `8`. Seul le YMAP source permet alors de retrouver la valeur exacte.

## Nom du package (1.4.5)

Le champ **Package name** accepte de 1 à 48 caractères parmi `a–z`, `0–9` et `_`. Pendant la saisie, le panneau indique la position du premier caractère à corriger ou la longueur à réduire. Cliquer sur **Export new package…** avec un nom invalide ramène au champ avant tout chargement. Une fois le nom corrigé, relancer l’export avec la zone déjà dessinée.

## Terrains dont la boîte YDR est décalée (1.4.4)

Pour les drawables statiques, l’export mesure les sommets de tous les niveaux de détail et utilise ces dimensions pour décider de la découpe. Cette correction récupère notamment la partie de `cs2_01_ground` qui traverse le magasin de Grapeseed. Refaire l’export CodeWalker pour récupérer la géométrie absente d’un ancien package.

## Placements, props et disposition Blender (1.4.3)

Lorsqu’un YMAP du jeu et un YMAP du projet placent le même archetype au même endroit, avec la même orientation, la même échelle et le même niveau de détail visuel, le scan garde le placement du projet. Les occurrences à d’autres positions sont conservées. La fenêtre de scan indique le nombre de placements remplacés.

Un prop HD identifié par les conventions de nommage RageQuit qui touche le bord de la zone conserve son modèle original, sa transformation et toute sa collision embarquée active. Les bâtiments, terrains, décals, LOD, collisions du monde et occlusions suivent la découpe habituelle. Refaire l’export CodeWalker pour récupérer les parties déjà découpées dans un ancien package.

La collection source `<nom>__assets` porte le type RageQuit `YTYP`. Sa sous-collection `asset`, de type RageQuit `Assets`, contient directement les Drawables et leurs enfants. Les props restent sous l’Empty `[PROPS]` et les repères MLO `[INT]` à la racine du YTYP. L’instance visible dans l’Asset Browser garde le nom `<nom>_assets`. La commande **Make Zone Package Editable** conserve les deux types de collection. Blender numérote les sous-collections `asset` supplémentaires dans un même fichier.

Les fichiers `.blend` générés s’ouvrent avec l’Asset Browser sur **Current File** à gauche (32 %), le viewport au centre (44 %) et une colonne à droite (24 %). L’Outliner occupe le haut de cette colonne et les Properties le bas. La disposition est enregistrée dans le fichier, avec ou sans génération des aperçus. Blender doit charger l’interface du fichier à l’ouverture (option **Load UI**).

## Sélection des intérieurs (1.4.2)

Le scan retient chaque placement MLO dont le pivot se trouve dans le polygone et entre les hauteurs Z de la zone, contour compris. Une fois retenu, son objet `[INT]` conserve toute la collision standard. Pour inclure explicitement un intérieur dont le pivot se trouve à l’extérieur, utiliser **Add viewport selection**. Les modèles extérieurs continuent à être sélectionnés par intersection avec la zone.

Le générateur peut aussi relire les packages 1.4.0 et 1.4.1 et filtrer leurs MLO à partir du contour enregistré. Ces deux versions ne consignaient pas les ajouts manuels. Pour conserver un MLO volontairement ajouté hors zone, refaire son export avec la 1.4.2.

## Entrées absentes d’un YDD de projet (1.4.1)

Un YMAP peut encore placer un LOD supprimé du YDD de la ressource FiveM. Le scan utilise alors les dimensions du YTYP pour déterminer si ce placement touche la zone. Si le projet fournit un modèle individuel du même type et de même hash, il est utilisé. Sinon, les entrées concernées apparaissent dans **View scanned sources…** et l’export les signale dans `REPORT.txt` et le manifeste. Les autres membres du dictionnaire restent exportables.

## Ressources FiveM et intérieurs (1.4.0)

Dans la fenêtre **Project** de CodeWalker, ouvrir le projet ou choisir **File → Open Folder** et sélectionner le dossier `stream` de la ressource. Dessiner la zone, puis cliquer sur **Scan zone**. La liste identifie la source du placement et celle du modèle ou du YBN intérieur. **View scanned sources…** permet de lire les chemins entiers et les YBN extérieurs candidats avant découpe.

Un fichier chargé dans le projet est prioritaire sur son homonyme dans les archives GTA. Le scan utilise les placements du YMAP du projet, les définitions du YTYP et les modèles et collisions effectivement chargés. Un placement d’origine peut donc utiliser le YDR modifié du projet. Les entrées de YDD et les fragments YFT sont pris en compte. Les textures externes résolues dans un YTD du projet accompagnent le modèle.

Le manifeste v4 consigne les chemins avec les préfixes `project:` et `game:`. Pour un HD conservé entier qui dépend du projet, le package contient le modèle RAGE, son XML et ses textures dans `zone_sources`. Blender utilise cette copie directement. Un HD vanilla conservé par référence utilise l’archive indiquée lors de la recherche via l’API. Les YBN extérieurs modifiés alimentent les collisions découpées du package. Dans Blender, sélectionner un mesh ou une instance et ouvrir **Propriétés de l’objet → Propriétés personnalisées → rq_zone_sources** pour retrouver les fichiers d’origine. Sur un mesh importé, `rq_zone_loaded_xml` indique également le fichier utilisé par Blender.

Chaque placement MLO crée dans `<nom>__assets` un objet `<nom du MLO> [INT]`. Son origine est le pivot du MLO dans le repère du package. Son mesh réunit la collision standard entière, y compris la partie qui déborde de la zone, sans matériaux. Si seul un `hi@` existe ou que la collision standard est absente, le repère est un Empty. Cette représentation sert à repérer l’intérieur dans Blender. Pour l’obtenir sur une zone déjà traitée, refaire le scan et l’export.

## Sols, décalques et bibliothèque Blender (1.3.0)

**Scan zone** retient les placements dont la boîte touche le volume dessiné, même si leur pivot est éloigné. À l'export, un YDR statique qui déborde est découpé suivant les côtés du polygone et les hauteurs Z. La coupe interpole les UV, les couleurs de sommets, les normales et les tangentes. Chaque morceau HD reçoit son YDR binaire et XML, une définition YTYP et un placement au pivot du package dans le YMAP. Le manifeste conserve le nom d'origine dans le champ `source`. Les HD entièrement contenus peuvent garder leur référence au modèle du jeu. Les fragments et modèles squelettiques qui demanderaient une découpe sont signalés dans `REPORT.txt`. Un ajout manuel de YDR utilise la même coupe.

Sous **Generate .blend after export**, choisir la racine de la bibliothèque avec **Browse…**. CodeWalker mémorise ce chemin et le transmet au générateur. Les nouveaux fichiers partagent le catalogue Blender `blender_assets.cats.txt` dans cette racine. Le générateur crée le catalogue au premier export, réutilise l'identifiant d'une rubrique `CodeWalker/<nom>` déjà définie et conserve les rubriques et libellés des artistes. Une fois cette racine déclarée comme bibliothèque dans Blender, les trois objets apparaissent sous les noms `<nom>_assets`, `<nom>_collision` et `<nom>_lod`.

La vignette `_assets` utilise les UV et les textures d'albédo avec un éclairage simple. Un matériau sans texture exploitable utilise sa couleur. Pour les grands ensembles, le calcul utilise le LOD du package qui tient dans le budget. La vignette de collision et celle des LOD gardent leur affichage uni. Pour récupérer une géométrie absente d'un ancien package, refaire le scan et l'export avec cette build. Pour actualiser seulement les noms et vignettes, régénérer le `.blend` avec le nouveau générateur.

## Générer des fichiers Blender automatiquement

**CodeWalker.ZoneBlendBuilder.exe** fonctionne seul : ses deux scripts Python sont intégrés à l'exécutable. Blender et Sollumz doivent être installés. Sélectionner le dossier contenant un package ou tous les exports, la destination des `.blend` et `blender.exe`. Le dossier des addons peut rester vide si Sollumz est installé normalement pour cette version de Blender. Pour les HD, laisser **XML HD** vide et démarrer l'API RageQuit configurée pour le jeu, ou sélectionner une bibliothèque de YDR/YFT XML avec textures. Les chemins de recherche propres à une scène Blender ouverte ne sont pas repris : le worker démarre sur une scène vierge.

Cliquer **Générer les .blend**. La sortie proposée est `_blends` à côté des packages. Le convertisseur produit **un `.blend` par bâtiment**, en ordre naturel. Les fichiers existants sont ignorés par défaut. Décocher **Ignorer les .blend déjà présents** autorise leur remplacement, uniquement après une nouvelle sauvegarde valide. Les exports avec `FAILED.txt` sont ignorés. Une erreur sur un bâtiment n'empêche pas le traitement des suivants. Une seule conversion utilise un dossier de sortie à la fois ; les autres attendent leur tour.

Chaque fichier contient les trois instances Assets, Collision et LOD directement à la racine, à leur pivot local zéro, et leurs collections sources modifiables dans `<nom>_sources`. Les textures sont empaquetées. Les trois **instances** sont marquées comme assets ; les sources restent accessibles sans créer trois entrées supplémentaires dans l'Asset Browser. `blender_assets.cats.txt` classe les assets dans `CodeWalker/<nom du bâtiment>`. Ajouter le dossier de sortie comme bibliothèque dans les préférences d'assets Blender. Les préférences Blender ne sont pas modifiées automatiquement.

**L'import et les aperçus sont deux processus Blender distincts.** L'import sauvegarde et publie d'abord le `.blend`. Le processus suivant génère ses vignettes dans une copie de travail. Il remplace le fichier publié après sauvegarde réussie. Si les aperçus échouent, plantent ou dépassent le délai, le `.blend` déjà enregistré reste disponible. Délais par défaut : 30 minutes pour l'import d'un bâtiment, 90 secondes pour les aperçus ; réglables dans l'interface. **Annuler** arrête le processus lancé par le convertisseur et conserve les fichiers déjà publiés. `build-report.json` et les journaux dans `logs` détaillent les résultats. Les réglages propres au convertisseur sont mémorisés dans `%LOCALAPPDATA%/CodeWalker/ZoneBlendBuilder/settings.json`.

Dans CodeWalker, **Open Blender file builder…** ouvre cet outil pour configurer les chemins. Cocher **Generate .blend after export** lance ensuite la conversion du nouveau package dès que l'export RAGE/XML est terminé. La fenêtre de progression du convertisseur reste indépendante de CodeWalker. Les exports existants peuvent être convertis directement par l'exécutable, sans nouveau scan.

Mode ligne de commande (les scripts et le `.NET Framework 4.8` sont fournis respectivement par l'exécutable et l'installation Windows existante) :

```text
CodeWalker.ZoneBlendBuilder.exe --input "C:\Users\Perrin\Desktop\Nouveau dossier" --output "C:\Users\Perrin\Desktop\Nouveau dossier\_blends" --blender "C:\Program Files\Blender Foundation\Blender 5.0\blender.exe"
```

Options : `--originals DOSSIER_XML`, `--addons DOSSIER_ADDONS`, `--api ADRESSE`, `--no-previews`, `--overwrite`, `--import-timeout SECONDES`, `--preview-timeout SECONDES`. Codes de retour : 0 si les conversions réussissent (éventuellement sans aperçus), 1 en cas d'échec d'import, 2 si le lot est annulé. Un chemin unique déposé sur l'exécutable ouvre l'interface avec ce dossier.

## Aperçus rapides et imports répétés (1.2.0)

L'ancien générateur copiait tous les objets et rendait une scène Workbench. La raffinerie contient 2 062 placements HD, 31 746 primitives de collision et 12 512 parties de collision de props : cette copie et le rendu pouvaient devenir très coûteux. Les aperçus utilisent désormais une projection trois quarts avec rasterisation CPU, sans scène de rendu, géométrie dupliquée, modificateurs ni GPU. Le budget par vignette est de **2 048 objets, 60 000 triangles pour la base et 24 000 pour les autres rôles, 12 millions de fragments et 12 secondes**. Au-delà du nombre d'objets ou de faces, un échantillonnage représente l'ensemble ; la vignette de base échantillonne les textures d’albédo disponibles. La géométrie réelle du fichier conserve tous ses éléments. Un dépassement du délai signale une vignette non générée et conserve un éventuel aperçu précédent. La capture native depuis le viewport reste disponible pour une image personnalisée.

Sollumz demandait aussi un `asset_generate_preview()` natif pour chaque modèle converti en asset. L'import de zone utilise maintenant sa conversion sans cette demande de rendu, puis rétablit la fonction d'origine en fin d'appel, y compris en cas d'erreur. Aucun fichier de l'addon installé n'est modifié. Seuls les trois aperçus de collections/instances sont calculés par le générateur de zone.

Les HD simples répétés ne sont convertis par Sollumz qu'une fois par modèle pendant l'import. Chaque occurrence reçoit toujours son propre objet, ses données de mesh indépendantes et son placement. Les hiérarchies de drawables complexes sont importées normalement. La console indique les étapes et le nombre de références HD traitées.

Pour les assets très denses, les vignettes Base et LOD choisissent le niveau LOD/SLOD le plus détaillé qui tient dans le budget de triangles. Cela évite une vignette trouée par un échantillonnage du HD ; les meshes HD du fichier restent intacts. Le processus d'aperçus charge aussi Sollumz avant d'ouvrir le fichier et vérifie les types de nœuds de matériaux avant de sauvegarder.

Validation : collection de **20 000 objets**, vignette plafonnée à 512 objets/4 000 triangles en environ **0,5 seconde** sur la machine de test ; contrôle du délai, de la conservation de l'image précédente et de l'absence de copies de scènes/meshes. Quatre placements d'un même prop vérifient une seule conversion, trois réutilisations, les rotations/échelles/positions et l'indépendance des données. Un `.blend` généré par l'exécutable a été rouvert pour vérifier ses trois assets, son catalogue, les sources modifiables, les textures empaquetées et la persistance des vignettes. Les tests C# vérifient notamment la conservation du `.blend` après délai dépassé ou annulation des aperçus, l'arrêt effectif du processus enfant, les fichiers existants et la file d'attente du dossier de sortie.

Rejeu complet de `lv_raffinery` sous Blender 5.0/Sollumz, avec les XML HD déjà en cache : **2 062 placements**, **1 628 conversions HD réutilisées**, **36 469 objets**, et trois assets dans un `.blend` d'environ **190 Mio**. Import et sauvegarde : environ **6 min 40 s** sur la machine de test, hors recherche/extraction API. Les trois vignettes utilisent respectivement environ 0,27 s, 0,41 s et 0,27 s de calcul ; la phase complète prend environ 10 s en incluant ouverture et sauvegarde. Le fichier a été rouvert pour vérifier les sources, les pivots, les textures empaquetées, les nœuds de matériaux et les aperçus persistants. Les avertissements d'export existants sur les lumières de carte LOD restent consignés.

Les **22 contrôles du convertisseur** et les **13 contrôles de l'éditeur CodeWalker** passent. Les tests du convertisseur couvrent aussi un lecteur/antivirus qui empêche temporairement le remplacement du rapport, et la remontée du diagnostic du worker dans l'interface.

Après un glisser-déposer d'un asset dans une autre scène, Blender peut conserver sa collection source comme dépendance sans la lier à l'Outliner de cette scène. Pour l'exposer, recharger `import_zone_package.py`, annuler le sélecteur d'import, sélectionner l'instance puis lancer **F3 > Show Zone Package Sources**. Dans le `.blend` généré lui-même, les trois sources sont déjà liées sous `<nom>_sources`.

## Plage d'enregistrement des petits sommets de collision (1.1.9)

L'export de `raffinery` s'arrêtait à `Writing hi@raffinery.ybn`. Le BVH calculé près de X = 2 757 m arrondissait la demi-largeur X d'une petite collision à 0,146484375 m, alors qu'un sommet local atteignait 0,146586418 m. Le pas d'enregistrement sur 16 bits, calculé uniquement à partir de cette largeur, était trop petit et le sommet était écrêté. Le contrôle des sommets détectait correctement cet écart de 0,102 mm.

`BoundGeometry.CalculateQuantum()` conserve l'étendue calculée à partir de la boîte et l'agrandit si nécessaire pour couvrir les valeurs absolues des sommets locaux, y compris les sommets « shrunk ». Les contrôles d'intégrité des YBN restent actifs. Le correctif concerne l'écriture des géométries YBN dans CodeWalker ; les fichiers source du jeu sont utilisés en lecture seule.

Validation : **882 contrôles C#**, dont un export de petite primitive avec les coordonnées et dimensions du rapport utilisateur, une comparaison binaire/XML et des tests de sérialisation à quatre positions du monde et trois échelles. Ces tests comparent aussi les sommets « shrunk » au pas réellement écrit. L'export reproduit le même échec avant correction et réussit après correction.

Le rejeu des sources du secteur `cs5` reprend les **304 placements HD** du YMAP en échec et leurs **667 parties de collision**. Le pivot est retrouvé en comparant les placements aux YMAP d'origine. Faute de manifeste dans le dossier en échec, le test utilise le rectangle enveloppant les LOD et une hauteur étendue ; il couvre une zone plus large que le contour utilisateur. Le rejeu échoue avant correction et réussit après correction : **195 011 triangles et 19 998 primitives**, avec comparaison des sommets et placements des trois couches YBN standard, `hi@` et `ma@`, en binaire et XML. Les **11 contrôles de l'éditeur** passent également.

Le dossier utilisateur `raffinery.partial-c1d59278` reste incomplet : le YBN standard est présent, mais `hi@raffinery.ybn` et le manifeste n'ont pas été finalisés. Il faut relancer le scan et l'export avec la nouvelle build. Les scripts d'import individuel et par lot sont inclus dans cette build.

## Vérification des collisions aux coordonnées du monde (1.1.8)

L'export de `sc1_15_build7` s'arrêtait à `Writing sc1_15_build7.ybn` avec `collision vertices moved during quantization`. La comparaison ajoutait le centre du monde aux petits sommets en simple précision avant de le soustraire. Sur les collisions originales de `sc1_15_0.ybn`, cela produisait un faux écart de 0,124 mm pour un écart réel d'environ 0,023 mm. Le contrôle calcule désormais séparément les différences de sommets et de centres en double précision. Le seuil de vérification et les données exportées restent identiques. Le rapport d'une éventuelle erreur précise aussi le bound, le sommet, les coordonnées et les écarts mesurés.

Validation : **749 contrôles de régression C#**, dont les primitives placées loin de l'origine et le rejet de sommets/centres/transforms volontairement décalés et de coordonnées non finies. Rejeu des 65 placements HD de l'export en échec, avec leurs 257 parties de collision et les fichiers `sc1_15_0.ybn`, `hi@sc1_15_0.ybn` et `ma@sc1_15_0.ybn`. Le test utilise le rectangle enveloppant les LOD générés ; le dossier en échec ne contient pas le manifeste permettant de retrouver le contour exact. Le même rejeu échoue avant correction et réussit après : **2 923 triangles et 643 primitives**, avec concordance des sommets et placements pour les trois couches binaires/XML. Les fichiers du package utilisateur sont conservés.

Le dossier utilisateur `.partial-871ce972` est incomplet : aucun YBN ni manifeste n'a été finalisé. Relancer avec cette build, puis scanner et exporter à nouveau. Le script Blender livré inclut aussi la génération des aperçus d'assets.

## Chargement des SLOD (1.1.7)

Le package `hw1_23_build1_asset_new` avait omis `hw1_lod_slod4` et `hw1_lod_emi_6_21_slod3` : son SLOD3 ne contenait que le proxy émissif. Dans `hw1_lod.ymap`, le modèle principal nommé `hw1_lod_slod4` est déclaré **SLOD3** ; le niveau du YMAP reste la référence, pas le suffixe du fichier.

L'ancien export arrêtait sa recherche de drawable après 10 secondes et omettait la ressource. Le nouveau chargeur attend explicitement les fichiers YDD/YDR/YFT, relance les requêtes rejetées ou évincées du cache et distingue fichier absent, entrée YDD absente et chargement en cours. Au bout de 45 secondes sans chargement, l'export s'arrête avec le nom de la ressource au lieu de produire ce niveau amputé. Un LOD absent arrête aussi l'export. Les limitations existantes pour les fragments ou les modèles skinnés restent signalées. `LODS.txt` indique chaque source, son niveau YMAP et son nombre de triangles après découpe, y compris les sources sans triangle conservé.

Validation : **687 contrôles de régression C#** et rejeu des sources SLOD3 originales contre le contour et le pivot du manifeste utilisateur. Le modèle principal contribue 1 474 triangles et le proxy 44, soit **1 518 triangles, dont 1 348 non émissifs**, contre le proxy seul dans l'ancien export. La troisième source ne conserve aucun triangle après découpe. Les versions binaire et XML concordent ; l'écart maximal au contour est de 0,0000054 m, lié à la précision flottante. Les fichiers du package utilisateur n'ont pas été remplacés. Relancer CodeWalker avec cette build, puis scanner et exporter dans un nouveau dossier pour appliquer le correctif.

## Import du package dans Blender

Correctif du script Blender du 15 octobre 2026 : le chemin du dossier du package est accepté en plus du fichier `manifest.json`. Le script trouve automatiquement le manifeste dans ce dossier, au lieu de tenter de lire le dossier comme un fichier (erreur Windows `Permission denied`). Si le manifeste manque, un message indique le fichier attendu. Aucun nouvel export ni changement de l'exécutable n'est nécessaire.

L'importeur peut également récupérer les modèles HD et leurs textures via l'API utilisée par RageQuit. Laisser **Original HD XML folder** vide et **Fetch HD via RageQuit API** coché. L'adresse et les chemins de recherche sont repris des réglages RageQuit de la scène ; sans l'addon, l'adresse par défaut est `127.0.0.1:5555`. Il faut que le service API soit lancé et configuré pour le jeu. Aucun HD n'est ajouté au package CodeWalker : les fichiers uniques sont extraits dans un sous-dossier de `%TEMP%/ragequit-blender/zone-hd`, puis placés selon le manifeste. Les nouvelles textures HD importées sont empaquetées dans Blender.

Les anciens manifestes ne donnent pas l'archive de chaque modèle HD. Si plusieurs fichiers correspondent, le script reprend le premier résultat comme le bridge RageQuit existant et consigne cet arbitrage dans `rq_zone_warnings` sur les instances du package, ainsi que `sources.json` dans le cache. Une bibliothèque XML explicite reste prioritaire et permet de choisir précisément une version. Les entrées YDD qui ne sont pas trouvées comme YDR individuels nécessitent encore cette bibliothèque. Les erreurs de recherche/extraction arrêtent l'import avant création des collections.

Validation du correctif : import réel de `hw1_23_build1_asset_new` dans Blender 5.0/Sollumz via l'API locale, avec 39 modèles distincts, 79 placements HD vérifiés, trois instances et 144 textures HD empaquetées. Les deux recherches ambiguës (`prop_weeddry_nxg02b`, `prop_weeds_nxg01b`) sont signalées. Les tests couvrent aussi les modèles absents, les réponses incorrectes, l'API inaccessible, les échecs d'extraction et la conservation de la scène ; le parcours avec bibliothèque XML reste validé.

## Import de tous les sous-dossiers (script du 18 octobre 2026)

Ouvrir `import_all_zone_packages.py` dans l'éditeur de texte Blender, puis **Run Script**. Garder `import_zone_package.py` à côté de ce script. Le dialogue est prérempli avec `C:\Users\Perrin\Desktop\Nouveau dossier` ; sélectionner un autre dossier si besoin, puis valider. Sollumz doit être activé. Laisser la bibliothèque HD vide pour récupérer les modèles via l'API RageQuit, qui doit être démarrée et configurée pour le jeu.

Le script trouve les manifestes dans tous les sous-dossiers et trie les packages par nom, en ordre naturel (`building_2` avant `building_10`). Chaque bâtiment conserve son groupe `<nom>_sources` modifiable, avec les collections Assets, Collision et LOD. Les trois instances restent directement à la racine de la scène, sans parent Empty ni collection intermédiaire. Les sources Collision et LOD gardent leur structure plate existante.

Par défaut, les bâtiments sont disposés sur une grille. Les trois instances d'un bâtiment partagent la même position ; les géométries sources conservent leur pivot local. Désactiver **Arrange instances in a grid** pour garder les instances à zéro. Un lot ajouté ensuite se place à droite des bâtiments déjà importés. Les instances Collision et LOD sont masquées initialement. Les aperçus d'assets sont générés par défaut ; cette option peut être désactivée pour accélérer l'import.

**Skip packages already imported** évite de réimporter les mêmes chemins de manifeste dans la scène courante. Les dossiers contenant `FAILED.txt` et les manifestes invalides sont ignorés. Un manifeste marqué `incomplete` uniquement à cause d'avertissements reste importable. Une erreur d'import est enregistrée et le lot continue. Le bilan détaillé apparaît dans le bloc de texte Blender **Zone Batch Import Report**, avec les packages importés, ignorés, les avertissements et les erreurs. Enregistrer le `.blend` une fois terminé. Le script n'enregistre pas automatiquement la scène ni les préférences.

Validation Blender 5.0/Sollumz : imports de plusieurs packages avec leurs XML réels, génération d'aperçus, découverte récursive, tri naturel, conservation des trois sources, instances à la racine, synchronisation des positions, poursuite après une ressource manquante, relance sans doublons et placement d'un nouveau lot. La découverte seule du dossier utilisateur trouve dix manifestes valides et l'ancien export `sc1_15_build7.partial-871ce972` à ignorer.

## Import en assets et affichage des collisions (script du 15 octobre 2026)

Les props suivent les mots-clés de `rage.api_entities_auto_check` (`prop_`, `_prop`, `csx_`, `cs_x_`, `v_res_`, `v_club_`, `v_corp_`, `v_serv_`, `v_ret_`, `v_ind_`, `v_ilev_`, `v_med_`). Ils passent toujours par l'import Sollumz **en asset**, comme dans RageQuit : un mesh sans hiérarchie ni objets lumière. Les métadonnées éventuellement conservées par Sollumz restent présentes. Le script lit les critères de l'opérateur enregistré quand il est disponible, sans modifier la liste de sélection API de la scène ; sinon il utilise la même liste intégrée.

Les autres HD utilisent la hiérarchie native Sollumz. Le retrait des bounds HD incorporés laisse les collisions statiques dans la collection Collision. Les LOD/SLOD générés sont importés en meshes. Les propriétés `rq_zone_import_mode` et `rq_zone_import_reason` décrivent le mode utilisé.

Les meshes de collision utilisent désormais l'affichage Blender normal (`TEXTURED`, sans superposition des arêtes), au lieu du wireframe forcé. Les occlusions restent en wireframe ; l'instance Collision reste masquée initialement, comme auparavant. Ces réglages sont conservés après conversion en objets éditables.

Validation sur `hw1_23_build1_asset_new` avec le convertisseur RageQuit : **78 HD simplifiés, une hiérarchie de bâtiment avec ses lumières, quatre LOD simplifiés et 998 meshes de collision en affichage normal**. Les tests vérifient aussi les critères de props, un drawable à plusieurs modèles, les positions des 79 occurrences et la conservation des transforms des meshes/lumières après déplacement, rotation et réalisation des instances. Aucune modification de CodeWalker ni nouvel export nécessaire : recharger le script mis à jour et réimporter le package.

## Positions des primitives et couches YBN (1.1.6)

La conservation de primitives provenant d'un grand BVH gardait son ancien `GeometryCenter`, même après extraction d'un petit sous-ensemble. Les sommets pouvaient alors dépasser la plage signée de 16 bits utilisée par le YBN : le binaire déplaçait ou déformait des collisions, malgré un nombre de primitives correct. Chaque groupe conservé est désormais recentré dans son propre repère, sans modifier sa position dans le package. La vérification après sérialisation compare les positions des sommets et les transformations, en plus des compteurs.

Les collisions sont séparées selon leur source : `<nom>.ybn` (standard), `hi@<nom>.ybn` (haute définition) et `ma@<nom>.ybn` (couche matériau). Chaque couche non vide possède son XML et partage le même pivot. Le manifeste passe en version 3 avec une liste `collisions` ; l'importeur fourni conserve la compatibilité avec les versions 1 et 2 et importe toutes les couches directement dans la même collection Collision. La propriété `rq_zone_collision_layer` identifie la couche sur chaque objet.

Validation : 680 contrôles C#, 36 imports Blender/Sollumz en binaire et XML, plus les imports d'un package à trois couches et d'un package HI seul. Un test avec des sommets éloignés de leur centre reproduit l'échec avant correction. Le contrôle renforcé détecte également le défaut dans `hw1_23_build1_assets`. La zone exacte enregistrée dans son manifeste a été rejouée contre les neuf YBN du jeu : 31 909 triangles et 779 primitives du monde, avec vérification des positions après écriture. Ce rejeu exclut les props ; leurs transformations et primitives sont couvertes par les tests dédiés. Un nouvel export complet reste nécessaire pour remplacer l'ancien package.

## Historique des collisions de props et des primitives (1.1.5 à 1.4.7)

Jusqu’à la version 1.4.7, l’export récupérait les bounds des props YDR/YDD et des fragments YFT, notamment l'archetype physique intact du LOD physique 1. Les transformations des pièces utilisent leur matrice locale et la pose d'origine du squelette, puis le placement de l'entité et le recentrage du package. Les références partagées entre drawable et archetype physique sont dédoublonnées par occurrence. L'état détruit et les collisions d'animation ne sont pas ajoutés. Le flag d'entité 4, qui désactive les collisions intégrées, est respecté.

Les **boîtes, sphères, capsules, cylindres et disques** sont pris en charge, ainsi que les boîtes/sphères/capsules/cylindres stockés comme polygones dans une géométrie YBN. Une primitive dont l'inclusion entière est confirmée reste une primitive native, avec ses transformations, matériaux et flags. Le test d'inclusion respecte aussi les creux des zones concaves ; pour les courbes, il utilise une enveloppe extérieure conservatrice et peut choisir la découpe très près d'une frontière.

Une primitive qui traverse la zone est convertie en triangles puis découpée sur le contour et les limites Z. Des faces de fermeture sont ajoutées sur les frontières de coupe, sans faces artificielles sur les arêtes internes de triangulation de la zone. Les boîtes sont triangulées exactement ; les courbes sont approchées par un maillage adaptatif visant un écart de corde de 5 mm, avec 16 à 128 segments autour de l'axe (la limite peut augmenter l'erreur pour les très grandes formes). Les primitives entièrement extérieures sont écartées. Les meshes de collision déjà triangulaires gardent leur traitement de surface précédent.

Les bounds YFT n'ont pas les filtres composites d'un YBN statique : si ces filtres sont absents, l'export applique les filtres généraux de collision du monde à la copie. Les flags existants et les matériaux sont conservés. Les physiques dynamiques de destruction ne sont pas recréées dans le YBN statique.

Le rapport et la boîte de fin distinguent **triangles**, **primitives natives conservées**, **primitives découpées** et **parties de collision de props traitées**. `COLLISIONS.txt` détaille la contribution de chaque occurrence/source après découpe, y compris les collisions désactivées par le placement. Le manifeste contient également `collision_stats`. Le YBN reste fourni en **binaire RAGE + XML**, et la relecture binaire vérifie les nombres de triangles et de primitives. L'importeur Blender conserve la séparation base/collision/LOD.

Il faut **réexporter depuis cette build** : un ancien package ne contient pas les données omises nécessaires pour recréer les collisions manquantes. Les fichiers existants et les ressources du jeu ne sont pas modifiés.

## Finalisation du dossier (1.1.4)

Windows pouvait refuser le renommage final du dossier `.partial-*` alors que toutes les ressources étaient déjà écrites. Un lecteur qui ouvre le dossier sans autoriser le partage de suppression suffit à reproduire ce cas ; le rapport seul ne permet pas d'identifier le processus qui bloquait l'export réel.

La finalisation effectue maintenant jusqu'à 12 tentatives, espacées de 250 ms, sur les erreurs d'accès/partage/verrouillage. L'attente s'effectue dans le worker, affiche une progression et reste annulable. Un fichier ou dossier de destination existant n'est jamais écrasé. Les autres erreurs restent des échecs explicites.

Si le renommage reste bloqué, le package terminé est conservé à son emplacement `.partial-*`, avec un fichier **FINALIZATION.txt** et une notification qui donne le chemin utilisable. Aucun `FAILED.txt` n'est créé pour ce seul refus de renommage. Le script Blender est copié avant la finalisation, afin qu'il soit disponible dans ce cas également. Les omissions de ressources signalées dans `REPORT.txt` restent applicables ; le champ `status: incomplete` du manifeste indique ces omissions, indépendamment de la réussite de l'écriture.

Un ancien `.partial-*` accompagné de `FAILED.txt` n'est pas automatiquement valide : les ressources doivent être vérifiées avant récupération. Le package réel `hw1_23_build1.partial-3ab96b89` a passé 345 contrôles de relecture binaire/XML (géométries, indices, shaders, données DDS, entités, YTYP, collisions et occlusions). Il contenait 4 LOD, 80 références HD, 5 055 triangles de collision et 1 362 triangles d'occlusion. Une copie récupérée a été créée séparément, avec contrôle SHA-256 des 321 fichiers copiés, conservation du dossier d'origine et archivage de l'erreur dans `RECOVERED-ERROR.txt`.

## Références HD et textures de LOD (1.1.3)

Les HD et props (niveaux HD et ORPHANHD) sont désormais référencés dans le YMAP avec leur archetype d'origine. Aucun YDR HD ni texture HD n'est copié. Leurs positions deviennent `position_source - pivot`, leurs rotations et échelles sont conservées. Le scan retient les HD dont l'origine se trouve dans le prisme ; **Add viewport selection** permet d'inclure explicitement ceux dont l'origine est dehors. Ces modèles restent entiers, avec leurs matériaux, lights, archetypes temporels et extensions d'origine. Ils dépendent des ressources du jeu/de la bibliothèque source. La prise en charge des repères MLO apparaît en 1.4.0.

Les LOD/SLOD, collisions et occlusions restent reconstruits et découpés. Le conflit de textures homonymes `prop_lod` est traité par renommage des variantes différentes et mise à jour des références des matériaux, uniquement dans les copies générées. Les variantes identiques sont mutualisées ; les noms générés évitent les noms et hashes déjà réservés. Des tests relisent le binaire et le XML et vérifient les données de texture attribuées à chaque shader.

Chaque ressource générée est fournie en **binaire RAGE + XML** : YMAP d'entités, YMAP d'occlusions, YTYP des LOD générés, YDR de chaque niveau produit et YBN si des collisions prises en charge subsistent. Le manifeste passe en version 2, avec une liste `references` pour les placements HD et une liste `assets` pour les fichiers générés. Le script Blender lit les versions 1 et 2.

## Correctif export YDR (1.1.2)

La découpe pouvait modifier le tableau des géométries sans remettre à jour les trois compteurs du modèle. Le calcul des tailles et des offsets binaires utilise ces compteurs avant l'écriture : une géométrie retirée provoquait une `IndexOutOfRangeException` dans `DrawableModel.BlockLength`. Une géométrie divisée en plusieurs blocs pouvait aussi produire une disposition binaire incorrecte.

La reconstruction synchronise maintenant les compteurs, la table de pointeurs, les bounds et les associations de shaders avant la sérialisation. Chaque YDR est relu et ses nombres de modèles, géométries, sommets, indices et associations de shaders sont contrôlés avant validation. Le rapport `FAILED.txt` et la boîte d'erreur indiquent également l'opération et la ressource en cours.

L'exception rapportée a été reproduite par un test avant correction. Deux régressions passent après correction : deux géométries réduites à une, et une géométrie divisée en deux buffers (60 003 indices conservés). Les avertissements concernant les ressources absentes/non prises en charge restent distincts de ce correctif. Un ancien dossier `.partial-*` reste un export incomplet ; relancer l'export avec la nouvelle build pour obtenir un package terminé.

## Correctif scan (1.1.1)

La v1.1 pouvait rester bloquée sur « World files are still loading » : le cache accepte au plus dix demandes en attente, et le scan ne redemandait pas les fichiers refusés lorsque cette file était pleine. Le chargement utilise maintenant au plus quatre demandes simultanées, rappelle les getters du cache jusqu'au chargement et récupère les nouvelles références si un fichier non chargé a été évincé. Les fichiers chargés sont conservés pendant le scan. La progression affiche les compteurs YMAP/YBN et le chemin du fichier attendu.

Le délai de 45 secondes s'applique à chaque fichier actif, pas à l'ensemble de la zone. En cas d'échec persistant, le message identifie la ressource ; le scan s'arrête sans la considérer comme exportée. La zone dessinée et la liste précédente restent disponibles, mais un nouveau scan réussi est requis avant export. Les fichiers ouverts dans le projet prennent priorité avant de demander leurs homologues du jeu. Le chargement des dictionnaires de textures à l'export utilise la même logique de relance.

La correction exige de lancer le nouvel exécutable ; elle ne modifie pas une instance déjà ouverte. Le dessin de la zone n'est pas transféré entre instances.

## Essai dans CodeWalker

1. Ouvrir la carte et attendre la fin du chargement. Ouvrir **Tools > Project window** ; le panneau **RageQuit Bridge** contient l'onglet **Zone package**.
2. Sélectionner un bâtiment dans le viewport, puis **Use selection as pivot**. Son origine devient le zéro du package, son nom est proposé dans le champ supérieur. Le recentrage est une translation : les axes du monde sont conservés.
3. Pour partir des objets sélectionnés, cliquer **Pre-draw from viewport selection**. Sinon régler **Minimum Z** et **Maximum Z**, puis tracer manuellement. Une vue plongeante facilite les déplacements XY.
4. **Draw / continue polygon**, puis clic gauche sur les surfaces pour chaque sommet. **Entrée**, clic droit ou **Finish polygon** ferme la zone et passe à l'édition des points. **Escape** quitte l'édition ; **Backspace/Ctrl+Z** annule une modification de points. Voir les commandes ci-dessous.
5. **Scan zone** collecte les candidats depuis les index spatiaux des YMAP/YBN. L'intersection des boîtes avec le prisme inclut les sols et décalques dont le pivot est extérieur. La découpe des triangles intervient à l'export. Les variantes YMAP suivent les filtres actifs de CodeWalker. Les fichiers du projet ouvert prennent priorité sur ceux du jeu.
6. **Add viewport selection** ajoute des occurrences à la liste. Les HD statiques et les LOD ajoutés passent par la même découpe. **Exclude highlighted entries** retire les lignes sélectionnées. **Clear zone** efface aussi ces corrections.
7. **Export new package…**, choisir un dossier parent. Le nom doit utiliser 1 à 48 lettres minuscules, chiffres ou `_`. Un sous-dossier portant ce nom est créé ; un dossier existant n'est jamais écrasé. Éviter d'éditer les sources pendant l'export.
8. Lire **REPORT.txt**. Les omissions et textures introuvables y figurent. En cas d'échec ou d'annulation, un dossier `.partial-*` et `FAILED.txt` conservent le diagnostic ; ce dossier n'est pas considéré comme terminé. L'exception est un refus persistant de renommage après écriture réussie : le message de succès et `FINALIZATION.txt` désignent alors le dossier utilisable malgré son suffixe `.partial-*`.

Commencer par un petit bâtiment statique et vérifier visuellement les coupes, les textures et les lights avant de constituer une bibliothèque.

## Création et édition de zone (1.1)

**Pré-dessin.** L'outil projette les triangles du meilleur niveau interne disponible des meshes statiques sélectionnés sur XY, calcule leur couverture puis suit le contour extérieur. Il conserve les creux d'un contour concave, au lieu de prendre une boîte englobante. **Contour precision (m)** règle la grille (0,10 m par défaut, minimum 0,02 m). La taille de grille est limitée à environ 2048 × 2048 : pour une très grande sélection, la précision est automatiquement adaptée et affichée dans le bilan. Le contour est simplifié, avec une tolérance initiale d'une demi-cellule, jusqu'à respecter 256 points. Ce pré-dessin est donc une approximation réglable ; contrôler les petites saillies avant découpe.

Les objets disjoints ou un contour ambigu sont entourés par une enveloppe convexe commune, avec un message explicite. Les trous intérieurs sont remplis : la zone d'export accepte un seul contour extérieur. Min/max Z sont proposés à partir des meshes, avec une marge de 5 cm. Les objets sélectionnés sont aussi ajoutés à la sélection d'export.

**Placement au clic.** Le rayon est recalculé à partir du pixel exact du clic et de la caméra courante, puis intersecté avec les triangles rigides effectivement affichés, en conservant la surface la plus proche. Les meshes masqués/proxies non affichés sont exclus. Les échelles non uniformes et transformations rigides de modèle sont prises en compte. Les déformations skinnées/cloth et les trous dus uniquement à l'alpha des textures ne sont pas évalués. Sans surface touchée, aucun point n'est ajouté. **Alt+clic** utilise explicitement le plan **Drawing plane Z** ; décocher **Place clicks on mesh surfaces** rend ce placement planaire permanent.

**Mode Zone points.** Accessible via **Edit zone points**, le menu de sélection de la barre d'outils ou la liste des modes de sélection. Les autres sélections, gizmos et raccourcis d'édition du monde sont suspendus pendant ce mode. Le contour possède des poignées bleues ombrées de taille constante à l'écran, rendues dans le buffer de dessin du viewport, sans entité ni ressource GTA supplémentaire. La poignée sélectionnée devient orange.

| Action | Commande |
| --- | --- |
| Choisir et déplacer un point | Clic gauche puis glisser la poignée ; déplacement XY à sa hauteur initiale |
| Accrocher un point à une surface | Maintenir **Shift** pendant le déplacement |
| Ajustement numérique | Champs **Point X**, **Point Y**, **Handle Z** |
| Ajouter un point sur une arête | **Ctrl+clic** près d'une arête du contour |
| Supprimer le point sélectionné | **Delete** ou bouton du panneau |
| Annuler une modification de points | **Ctrl+Z**, **Backspace**, ou **Undo zone point edit** |
| Annuler le glissement en cours | **Escape** pendant le glissement |
| Tourner la caméra en édition | Glisser avec le bouton droit ; molette pour zoomer |
| Revenir à la sélection des objets | **Escape**, **Entrée**, **Exit zone editing / select objects**, ou choisir un autre mode |

Les poignées conservent la hauteur de la surface cliquée pour rester sous le curseur. La zone exportée reste un prisme XY : **Handle Z** positionne la poignée, tandis que **Minimum Z / Maximum Z** déterminent les coupes en hauteur. Modifier **Drawing plane Z** réaligne toutes les poignées sur ce plan. Les données de dessin ne sont pas encore sauvegardées comme un projet de zone réouvrable ; le manifeste conserve la zone lors de l'export.

**Affichage.** Le volume a des faces bleues légèrement transparentes, des contours et des poignées affichées au premier plan pendant l'édition. Le remplissage est recalculé à chaque modification. Un polygone invalide (croisement, points superposés, hauteur vide) devient rouge et perd son remplissage ; l'export refuse cette zone jusqu'à correction. L'annulation de points n'annule pas les changements de pivot ou des bornes Z.

## Fichiers produits

| Fichier | Contenu |
| --- | --- |
| `<nom>.ymap` | Références HD d'origine recentrées, LOD générés et liens LOD reconstruits |
| `<nom>_occl.ymap` | Occlusions seules, découpées en triangles |
| `<nom>.ytyp` | Définitions des nouveaux drawables |
| `<nom>_lod.ydr`, `_slod1.ydr`, etc. | Regroupement des sources présentes par niveau de LOD de carte |
| `<nom>.ybn` | Collisions centralisées : triangles découpés et primitives natives conservées |
| `*.xml` et dossiers de textures DDS | Versions destinées à l'import Sollumz |
| `manifest.json` | Fichiers, rôles, pivot d'origine, zone et avertissements |
| `import_zone_package.py` | Import et conversion en objets éditables dans Blender |
| `COLLISIONS.txt` | Contribution de chaque source/placement au YBN, après découpe |
| `LODS.txt` | Sources des LOD, niveaux YMAP et triangles conservés après découpe |

Les positions sont intégrées dans les nouvelles géométries LOD ; leurs occurrences YMAP ont une transformation identité. Les références HD conservent une transformation relative au pivot. Les sources du jeu restent intactes. Les textures résolues sont intégrées dans les YDR LOD ; les variantes homonymes différentes sont renommées et leurs shaders mis à jour.

La coupe crée des sommets aux intersections et interpole les attributs, dont les UV. Pour les meshes de drawable, les meshes de collision existants et les occlusions, elle ne ferme pas les surfaces ouvertes. Les primitives de collision converties reçoivent des faces de fermeture sur les limites de la zone. Les boîtes d'occlusion deviennent des surfaces triangulées découpées.

## Import dans Blender

Cette v1 fournit un script indépendant utilisant Sollumz ; elle ne modifie pas l'addon ragequit installé.

1. Activer **Sollumz**. Dans l'espace **Scripting**, ouvrir `import_zone_package.py` et cliquer **Run Script**.
2. Choisir le `manifest.json` du package. Pour les références HD, laisser **Original HD XML folder** vide et **Fetch HD via RageQuit API** coché pour utiliser le service RageQuit, ou choisir un dossier de modèles d'origine `.ydr.xml`/`.yft.xml` et de textures DDS, exploré récursivement. Les entrées YDD doivent être disponibles comme YDR individuels dans cette bibliothèque. Les fichiers nécessaires sont vérifiés avant de modifier la scène ; les modèles absents sont signalés. Pour importer ensuite un autre package dans la même session : **F3 > Import CodeWalker Zone Package**.
3. L'import crée trois collections sources marquées comme assets : `<nom>__assets` (meshes et drawables), `<nom>_collision` et `<nom>_lod`, rangées sous `<nom>_sources` dans l'Outliner. Les meshes LOD/SLOD sont directement dans `<nom>_lod`. Collisions standard/HI/matériau et occlusions sont directement dans `<nom>_collision`, sans sous-collections. Les hiérarchies d'objets nécessaires aux bounds sont conservées. Ce sont les collections réellement référencées par les instances : modifier leurs objets met à jour toutes les instances.
4. Les trois instances sont directement à la racine **Scene Collection** dans l'Outliner, à l'origine commune, sans collection de placement ni Empty de contrôle parent. Chaque instance se déplace indépendamment ; sélectionner les trois pour transformer tout le package ensemble. Les instances collision et LOD sont masquées au départ ; les afficher via l'Outliner pour inspection ou sélection dans le viewport. Masquer les autres meshes LOD dans l'Outliner pour n'afficher qu'un niveau à la fois. Le niveau reste indiqué par le nom du mesh et sa propriété `rq_zone_lod_level`.
5. Sélectionner les instances à convertir, puis **F3 > Make Zone Package Editable**. Les objets remplacent uniquement ces instances en conservant leur placement et les hiérarchies internes nécessaires, sans ajouter d'Empty parent. Les autres instances et les collections sources restent disponibles. L'option **Independent meshes** copie aussi les données ; sinon les meshes restent partagés. Les objets techniques restent masqués après conversion. Les anciens imports avec Empty de contrôle restent pris en charge.
6. Sauvegarder le `.blend` dans un dossier déclaré comme bibliothèque d'assets Blender. Les trois collections peuvent ensuite être instanciées séparément au même pivot. Le script ne sauvegarde pas automatiquement et ne génère pas encore d'asset unique pilotant les trois collections par un seul glisser-déposer.

### Vignettes des assets

L'option **Generate asset previews**, activée par défaut dans le sélecteur d'import, crée une vignette CPU simplifiée pour chaque collection source et son instance, en vue trois quarts avec fond transparent et des budgets limités (voir 1.2.0). La vignette est intégrée au datablock Blender et reste présente lorsque l'instance est ensuite marquée **Mark as Asset**. Les sources, leur visibilité et leurs transformations restent intactes. Pour la collection LOD, la vignette montre le niveau le plus détaillé présent, sans superposer les différents niveaux. Un échec de vignette est signalé sans annuler l'import.

Pour une scène déjà importée : recharger `import_zone_package.py`, exécuter le script puis annuler le sélecteur d'import. Sélectionner l'instance dans la scène et lancer **F3 > Generate Zone Asset Preview**. Plusieurs instances sélectionnées peuvent être traitées ensemble. Cette commande remplace leur vignette ainsi que celle de leur collection source éditable. Aucun nouvel export ou import n'est requis.

Pour choisir son cadrage ou utiliser les textures du viewport, Blender 5.0 dispose d'une [capture native de vignette](https://docs.blender.org/manual/en/5.0/editors/asset_browser.html#bpy-ops-asset-screenshot-preview) :

1. Ouvrir le `.blend` source de la bibliothèque et cadrer le bâtiment dans le viewport, avec le mode d'affichage souhaité.
2. Dans l'Asset Browser, choisir **Current File**, sélectionner l'asset à modifier puis ouvrir la barre latérale avec **N**.
3. Dans **Preview**, ouvrir le menu à droite de la vignette et choisir **Capture Screenshot Preview**.
4. Tracer un rectangle entièrement dans le viewport autour du bâtiment. Blender remplace la vignette de l'asset sélectionné ; la collection et l'instance restent deux assets distincts si les deux sont marquées.
5. Sauvegarder le `.blend` pour conserver la vignette dans la bibliothèque. Refaire la capture autant que nécessaire.

Validation : trois aperçus non vides sur une fixture et sur le bâtiment réel, commande de régénération, conservation des sources et de l'état de scène, puis sauvegarde/réouverture vérifiant les pixels des vignettes de collection et d'instance. La capture interactive utilise la commande native Blender ; elle n'est pas remplacée par un opérateur personnalisé.

Le dossier `<nom>_sources` est masqué avec l'œil au départ pour éviter de superposer les originaux aux instances. Pour modifier la source sans casser les instances, sélectionner une instance puis **F3 > Show Zone Package Sources** : la collection correspondante devient accessible dans l'Outliner. Modifier ses meshes/drawables à l'origine commune, puis remasquer `<nom>_sources` avec son œil. Les sources de collision et LOD ont aussi leur propre œil, masqué initialement. Seul le dossier englobant est exclu du rendu ; les collections instanciées restent rendues normalement.

La commande fonctionne également pour les anciens imports dont les sources n'étaient pas liées à la scène, et pour une instance de collection de zone déposée depuis l'Asset Browser. Elle relie les collections existantes sans dupliquer les objets ou les données. Pour l'utiliser dans une scène déjà importée : recharger le script, l'exécuter, annuler le sélecteur d'import, puis utiliser la commande F3. Aucun nouvel export ou import du package n'est nécessaire. **Make Zone Package Editable** reste disponible pour casser les instances quand c'est souhaité.

Validation : présence des sources dans l'Outliner, modification d'un sommet répercutée dans deux instances, récupération d'un ancien import, commandes répétées sans doublons, instance sans contrôle parent issue du workflow Asset Browser et nouvel import avec une collection source active mais masquée. Deux rendus Cycles comparés pixel par pixel confirment que l'ajout des sources à la scène ne double pas la géométrie et n'empêche pas le rendu des instances.

Ne pas importer une seconde fois le YMAP d'entités dans Blender : les positions sont déjà appliquées par le script (géométrie LOD recentrée et placements des références HD). Les collisions intégrées aux modèles HD importés sont retirées de la collection base pour utiliser le YBN découpé du package. Après réouverture de Blender, relancer le script pour retrouver ses commandes F3.

## Périmètre et limites

- **Implémenté :** polygone + hauteur, ajout/exclusion d'entités, références HD d'origine recentrées, découpe des LOD statiques YDR/entrées YDD, collisions des YBN statiques, primitives conservées ou découpées, collisions triangulaires et occlusions ; regroupement par niveau de LOD de carte ; deux YMAP séparés ; import en trois collections et réalisation des instances.
- **Lumières :** les ressources HD référencées par le YMAP conservent leurs lights d'origine sans coupe. Dans Blender, les HD hors props avec lumières gardent leur hiérarchie ; les props et LOD sont importés en meshes seuls conformément au choix décrit ci-dessus. Pour les fichiers LOD reconstruits, les lights de drawable dont la position est dans le volume sont conservées et recentrées. Leur portée lumineuse n'est pas découpée. Les plans de culling des lights nécessitent une vérification, signalée dans le rapport. Les lumières LOD/distant stockées directement dans les YMAP sont omises.
- **Limites de reconstruction :** Les MLO sont représentés dans Blender par leur repère [INT]. Les limites suivantes concernent les LOD fragments YFT ou avec squelette, bounds Cloth et types non reconnus, extensions des LOD, échelles négatives des LOD. Les time archetypes des LOD générés sont convertis en variantes statiques avec avertissement. Le rapport ne garantit donc pas une copie exhaustive de toute la hiérarchie GTA.
- **Collisions HD d'origine :** dans un chargement RAGE du YMAP, une référence HD utilise les collisions de sa ressource d’origine selon ses flags de placement. Les YBN de zone contiennent uniquement les collisions statiques sources. Dans Blender, le script retire ces bounds d'origine et utilise le YBN découpé. Les limites d'extraction du YBN restent indiquées dans le rapport.
- La recherche dépend des index spatiaux et des ressources disponibles dans le cache. Elle ne suit pas encore récursivement tous les parents LOD d'une entité ajoutée manuellement ; vérifier la liste des candidats et les niveaux produits.
- Les LOD sont extraits des sources trouvées, pas générés par décimation. Les distances de transition sont des valeurs initiales à ajuster. Aucune validation en jeu/FiveM n'a encore été effectuée.
- Les collisions reconstruites conservent les matériaux et principaux flags de bounds ; la topologie, les voisinages et les BVH sont reconstruits. Les données fines de collision et le comportement physique doivent être contrôlés sur des assets réels.
- La conversion Blender ne gère pas les instances imbriquées ajoutées manuellement après import. Elle les refuse sans supprimer les instances d'origine.

## Validation et rebuild

Les tests C# vérifient les coupes convexes/concaves, l'interpolation, les limites Z, l'absence de doublons sur les diagonales internes, la préservation des sources et la relecture des fichiers natifs YDR/YBN/YMAP/YTYP. Un test d'intégration Blender importe un package de contrôle, vérifie les trois collections et réalise les instances après déplacement/rotation.

Résultat v1.1 : **371 vérifications C# géométrie/export** et **11 vérifications du panneau d'édition**. Les tests supplémentaires couvrent le contour concave, plusieurs objets disjoints, l'annulation, les rayons perspective/orthographique, les meshes tournés avec échelle non uniforme, l'insertion/suppression de points, les instantanés de rendu et la conservation du Z cliqué. Le test du panneau instancie les contrôles sans ouvrir la carte ; il ne valide pas visuellement le rendu Direct3D.

Résultat v1.1.1 : **431 vérifications C#** et **11 vérifications du panneau réussies**. La régression du chargement simule une file initialement saturée à dix entrées puis une demande de quarante fichiers, une référence évincée, un fichier absent, une annulation et un timeout avec identification de la ressource. Le scan sur la scène réelle de l'utilisateur reste à confirmer dans l'application.

Résultat v1.1.2 : **442 vérifications C# réussies**, avec les deux cas de changement du nombre de géométries, relecture binaire et contrôle de préservation des sources. Le package réel `hw1_23_build1` doit être réexporté depuis l'application ; le fichier d'erreur seul ne contient pas les meshes ni les points de la zone permettant de rejouer cet export à l'identique.

Résultat v1.1.3 : **378 vérifications C# réussies** sur le nouveau mode (les HD ne passent plus dans les assertions de sommets découpés), dont références HD/ORPHANHD sans drawable chargé, ajout hors zone, conservation des transformations et des sources, absence de copies HD, couples binaire/XML, collisions de textures avec contenus différents, mutualisation des contenus identiques et liens matériaux après relecture binaire/XML. L'import Blender 5.0 + Sollumz, la résolution des originaux, leur placement, les trois collections et la réalisation après rotation sont également testés. La scène réelle reste à réexporter pour validation visuelle.

Résultat v1.1.4 : **392 vérifications C# réussies**. Les nouveaux tests reproduisent le refus Windows avec un handle de dossier réellement ouvert sans partage de suppression, puis couvrent sa libération, l'annulation, une destination existante et un verrou persistant pendant un export complet. Ils vérifient aussi la présence de l'importeur et des couples binaire/XML dans le dossier conservé.

Résultat v1.1.5 : **671 vérifications C# réussies** et **18 imports de collisions Blender 5.0 + Sollumz réussis**. Couverture : cinq types de bounds natifs, quatre primitives polygonales, conservation des types/matériaux et transformations non uniformes après relecture binaire/XML, coupes fermées, primitive contenant toute la zone, exclusion hors zone, contour concave, pièces YFT avec transformations de bones, dédoublonnage, flag d'entité désactivant les collisions et fixture YFT réelle Sollumz. Le bâtiment de l'utilisateur doit être réexporté et vérifié visuellement ; ces tests ne constituent pas un essai en jeu.

L'import/réalisation avait également été validé sous **Blender 5.0 + Sollumz** dans la v1, sans modification de ce chemin dans la v1.1. Le processus Blender se termine avec le code 0 ; la dépendance native `pymateria/nanobind` émet cependant des diagnostics de références non libérées à sa fermeture. L'audit NuGet des dépendances du projet de tests n'a pas pu joindre le service réseau ; les compilations réussissent.

Cela ne remplace pas un essai interactif sur un bâtiment réel. Le viewport de ce nouvel outil et le résultat en jeu restent à valider manuellement.

Depuis la racine du dépôt, dans PowerShell, utiliser MSBuild **64 bits** :

```powershell
& 'C:\Program Files\Microsoft Visual Studio\18\Professional\MSBuild\Current\Bin\amd64\MSBuild.exe' CodeWalker\CodeWalker.csproj /t:Build /p:Configuration=Release /p:Platform=AnyCPU /p:UseSharedCompilation=false /p:OutDir=D:\GitHub\CodeWalker\CodeWalker\bin\ZoneEditor-v1.5.1\ /nr:false /v:minimal /nologo
```

Tests : projet console `CodeWalker.ZoneTests/CodeWalker.ZoneTests.csproj` ; son exécutable accepte un chemin de fixture YDR XML puis un dossier de sortie optionnel. Le test Blender est `tools/test_zone_blender.py`, à lancer avec `--background --factory-startup --python-exit-code 1 --python`, puis `-- <package> <dossier-addons>`. Les fixtures Sollumz existantes sont lues sur place et ne sont pas copiées dans les sources.

Pour les contrôles d'édition : `CodeWalker.ZoneTests.exe --editor <chemin-absolu-vers-CodeWalker.exe>`.

Pour relire un package existant sans le modifier : `CodeWalker.ZoneTests.exe --validate-package <chemin-absolu-du-package>`.
