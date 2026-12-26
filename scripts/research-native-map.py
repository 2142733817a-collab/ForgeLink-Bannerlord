#!/usr/bin/env python3
"""Read-only inventory of installed Native prefab definitions and sample scenes.

Only names, source locations, simple classifications and aggregate observations
are written. No game assets or scene files are copied or changed.
"""
import argparse
import collections
import csv
import math
import re
import statistics
import xml.etree.ElementTree as ET
from pathlib import Path

MAX_XML = 64 * 1024 * 1024
CULTURES = ('aserai', 'battania', 'empire', 'khuzait', 'sturgia', 'vlandia')
SCENES = (
    ('Native', 'mp_battle_map_002'), ('Native', 'mp_siege_map_003'),
    ('Native', 'mp_skirmish_map_002f'), ('Native', 'mp_sergeant_map_008'),
    ('SandBoxCore', 'battania_village_k'), ('SandBoxCore', 'empire_village_003'),
    ('SandBoxCore', 'sturgia_village_l'), ('SandBoxCore', 'sturgia_town_b'),
    ('SandBoxCore', 'khuzait_castle_002'), ('SandBoxCore', 'battle_terrain_v'),
    ('SandBox', 'khuzait_village_g'), ('SandBox', 'arena_empire_a'), ('SandBox', 'aserai_village_m_navalraid'),
    ('SandBox', 'empire_village_x_navalraid'),
    ('SandBoxCore', 'aserai_village_e'), ('SandBoxCore', 'vlandia_village_g'),
)
# Labels organize examples from this installed Native data; they do not constrain
# a culture to a single terrain palette. Multiplayer styles are inferred from
# prefab sources, not an official scene-culture field.
SCENE_CULTURES = {
    ('SandBoxCore', 'battania_village_k'): ('battania', 'village name'),
    ('SandBoxCore', 'empire_village_003'): ('empire', 'village name'),
    ('SandBoxCore', 'sturgia_village_l'): ('sturgia', 'village name'),
    ('SandBox', 'khuzait_village_g'): ('khuzait', 'village name'),
    ('SandBox', 'aserai_village_m_navalraid'): ('aserai', 'naval raid village name'),
    ('SandBox', 'empire_village_x_navalraid'): ('empire', 'naval raid village name'),
    ('Native', 'mp_battle_map_002'): ('vlandia', 'style inferred from Native Vlandian building prefabs; not an official culture tag'),
    ('Native', 'mp_skirmish_map_002f'): ('vlandia', 'style inferred from Native Vlandian building prefabs; raw terrain weights not verified'),
}


def parse(path):
    if not path.is_file() or path.stat().st_size > MAX_XML:
        raise ValueError(f'XML file missing or too large: {path}')
    return ET.parse(path).getroot()


def clean(value):
    return str(value or '').replace('\t', ' ').replace('\r', ' ').replace('\n', ' ')


def write_tsv(path, rows):
    path.write_text(''.join('\t'.join(clean(v) for v in row) + '\n' for row in rows), encoding='utf-8')


def append_terrain_study(rows, path):
    if path is None:
        return rows
    known_scenes = {r[0] for r in rows[1:] if r[1] == 'source'}
    with path.open(encoding='utf-8', newline='') as stream:
        records = list(csv.reader(stream, delimiter='\t'))
    if not records or records[0] != list(rows[0]):
        raise ValueError('Unexpected terrain study header')
    by_scene = collections.defaultdict(list)
    for record in records[1:]:
        if len(record) != 4 or record[0] not in known_scenes or record[1] != 'terrain-study':
            raise ValueError('Unexpected terrain study row')
        by_scene[record[0]].append(tuple(record))
    result = [rows[0]]
    for row in rows[1:]:
        result.append(row)
        if row[1] == 'source':
            result.extend(by_scene[row[0]])
    return result


def category(path):
    stem = path.stem.lower()
    for culture in CULTURES:
        if stem == 'archhitecture_' + culture:
            return 'culture-' + culture
        if stem == 'castle_' + culture or stem.startswith('castle_' + culture + '_'):
            return 'castle-' + culture
    if stem.startswith('props_'):
        return 'clutter-' + stem[6:]
    if stem.startswith('natural_'):
        return 'nature-' + stem[8:]
    return 'native-' + stem


def safe_kind(entity):
    if entity.find('./visibility_masks/visibility_mask[@name="visible_only_when_editing"][@value="true"]') is not None:
        return 'editor-only; inspect separately'
    container = entity.find('components')
    components = list(container) if container is not None else []
    allowed = {'components', 'physics', 'transform'}
    simple = (all(child.tag in allowed for child in entity) and
              len(components) == 1 and components[0].tag == 'meta_mesh_component' and
              entity.find('.//script') is None and entity.find('.//children') is None and entity.find('.//game_entity') is None)
    return 'simple-candidate' if simple else 'complex-or-unclassified'


def asset_rows(native):
    rows = [('category', 'prefab', 'mesh', 'source', 'classification')]
    counts = collections.Counter()
    for path in sorted((native / 'Prefabs').glob('*.xml')):
        root = parse(path)
        for e in root.findall('./game_entity'):
            name = e.get('name', '')
            if not re.fullmatch(r'[A-Za-z0-9_.-]{1,128}', name):
                continue
            mesh = e.find('./components/meta_mesh_component')
            mesh_name = mesh.get('name', '') if mesh is not None else ''
            group = category(path)
            rows.append((group, name, mesh_name, 'Native/Prefabs/' + path.name, safe_kind(e)))
            counts[group] += 1
    return rows, counts


def terrain_rows(native):
    rows = [('kind', 'name', 'details', 'source')]
    path = native / 'ModuleData' / 'terrain_materials.xml'
    root = parse(path)
    for material in root.findall('./terrain_material'):
        textures = {e.get('type'): e.get('name') for e in material.findall('./textures/texture')}
        meshes = [e.get('name', '') for e in material.findall('./meshes/mesh')]
        detail = 'flora=' + material.get('is_flora_layer', '?') + '; physics=' + material.get('physics_material', '') + \
            '; scale=' + material.get('scale', '') + '; diffuse=' + textures.get('diffusemap', '') + \
            '; normal=' + textures.get('normalmap', '') + '; area=' + textures.get('areamap', '') + \
            '; splat=' + textures.get('splattingmap', '') + \
            ('; meshes=' + ','.join(meshes[:12]) if meshes else '')
        rows.append(('terrain-template', material.get('name', ''), detail, 'Native/ModuleData/terrain_materials.xml'))
    return rows


def flora_rows(native):
    rows = [('kind', 'name', 'details', 'source')]
    path = native / 'ModuleData' / 'flora_layer_sets.xml'
    for group in parse(path).findall('./layer_flora_set'):
        for mesh in group.findall('./layer_flora/mesh'):
            fields = ('density', 'seed_index', 'colony_radius', 'colony_threshold', 'size_min', 'size_max', 'weight_offset')
            details = 'mesh=' + mesh.get('name', '') + '; ' + '; '.join(k + '=' + mesh.get(k, '') for k in fields)
            rows.append(('layer-set', group.get('name', ''), details, 'Native/ModuleData/flora_layer_sets.xml'))
    path = native / 'ModuleData' / 'flora_kinds.xml'
    for kind in parse(path).findall('./flora_kind'):
        flags = ','.join(e.get('name', '') for e in kind.findall('./flags/flag') if e.get('value') == 'true')
        seasons = ','.join(e.get('season', '') for e in kind.findall('./seasonal_kind'))
        rows.append(('flora-kind', kind.get('name', ''), 'flags=' + flags + '; seasons=' + seasons,
                     'Native/ModuleData/flora_kinds.xml'))
    return rows


def position(entity):
    transform = entity.find('./transform')
    if transform is None:
        return None
    try:
        values = tuple(float(v.strip()) for v in transform.get('position', '').split(','))
        if len(values) == 3 and all(math.isfinite(v) and abs(v) < 1e6 for v in values):
            return values
    except ValueError:
        pass
    return None


def scene_rows(modules, include_entities=True):
    rows = [('scene', 'kind', 'name', 'observation')]
    for module, scene in SCENES:
        folder = modules / module / 'SceneObj' / scene
        path = folder / 'scene.xscene'
        if not path.is_file():
            continue
        root = parse(path)
        terrain = root.find('./terrain')
        edit = modules / module / 'SceneEditData' / scene / 'terrain_ed.bin'
        key = module + '/' + scene
        rows.append((key, 'source', 'scene.xscene', 'editable terrain data=' + str(edit.is_file()).lower()))
        culture = SCENE_CULTURES.get((module, scene))
        if culture:
            rows.append((key, 'culture', culture[0], culture[1] + '; verify against the current version and scene'))
        if terrain is not None:
            rows.append((key, 'terrain', 'dimensions', 'nodes=' + terrain.get('node_dimension_x', '?') + 'x' +
                         terrain.get('node_dimension_y', '?') + '; size=' + terrain.get('node_size', '?') +
                         '; min=' + terrain.get('min_height', '?') + '; max=' + terrain.get('max_height', '?')))
            for layer in terrain.findall('./layers/layer'):
                summer = layer.find('./summer')
                if summer is None:
                    continue
                textures = {e.get('type', ''): e.get('name', '') for e in summer.findall('./textures/texture')}
                meshes = summer.findall('./meshes/mesh')
                details = 'physics=' + summer.get('physics_material', '') + '; flora-layer=' + summer.get('is_flora_layer', '') + \
                    '; scale=' + summer.get('scale', '') + '; diffuse=' + textures.get('diffusemap', '') + \
                    '; area=' + textures.get('areamap', '') + '; splat=' + textures.get('splattingmap', '') + \
                    '; flora-meshes=' + ','.join(m.get('name', '') for m in meshes[:12])
                rows.append((key, 'summer-layer', layer.get('name', ''), details))
                for season in ('summer', 'fall', 'winter', 'spring'):
                    definition = layer.find('./' + season)
                    if definition is None:
                        continue
                    for mesh in definition.findall('./meshes/mesh'):
                        fields = ('density', 'seed_index', 'colony_radius', 'colony_threshold', 'size_min', 'size_max', 'weight_offset')
                        detail = 'layer=' + layer.get('name', '') + '; season=' + season + '; ' + \
                            '; '.join(field + '=' + mesh.get(field, '') for field in fields)
                        rows.append((key, 'layer-flora', mesh.get('name', ''), detail))
        if not include_entities:
            continue
        entities = root.findall('./entities/game_entity')
        prefabs = collections.Counter(e.get('prefab', '') for e in entities if e.get('prefab'))
        rows.append((key, 'entities', 'root-instances', 'count=' + str(len(entities)) + '; most-common=' +
                     ', '.join(name + ':' + str(count) for name, count in prefabs.most_common(15))))
        grouped = collections.defaultdict(list)
        for entity in entities:
            name = entity.get('prefab', '')
            p = position(entity)
            if p is not None and re.search(r'(tree|forest|pine|birch|oak|rock|house|cottage|barrel|crate|basket|wall|fence)', name, re.I):
                grouped[name].append(p)
        for name, points in sorted(grouped.items(), key=lambda pair: -len(pair[1]))[:12]:
            if len(points) < 3 or len(points) > 1000:
                continue
            nearest = []
            for i, a in enumerate(points):
                distances = [math.hypot(a[0]-b[0], a[1]-b[1]) for j, b in enumerate(points) if i != j]
                distances = [d for d in distances if d > 0.05]
                if distances:
                    nearest.append(min(distances))
            if nearest:
                nearest.sort()
                rows.append((key, 'origin-spacing', name, 'instances=' + str(len(points)) + '; median=' +
                             format(statistics.median(nearest), '.2f') + '; p10=' + format(nearest[len(nearest)//10], '.2f') +
                             '; p90=' + format(nearest[min(len(nearest)-1, len(nearest)*9//10)], '.2f') +
                             ' scene units (XY origins; overlaps <=0.05 omitted; not clearances)'))
    return rows


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--game', required=True, type=Path)
    parser.add_argument('--output', required=True, type=Path)
    parser.add_argument('--terrain-only', action='store_true',
                        help='Inspect only scene terrain, layers and flora; skip prefab and entity inventory')
    parser.add_argument('--terrain-study', type=Path,
                        help='Merge separately measured, read-only scene terrain statistics from a TSV report')
    args = parser.parse_args()
    modules = args.game / 'Modules'
    native = modules / 'Native'
    if not (native / 'Prefabs').is_dir():
        raise SystemExit('Native prefab directory not found.')
    args.output.mkdir(parents=True, exist_ok=True)
    if args.terrain_only:
        scenes = append_terrain_study(scene_rows(modules, include_entities=False), args.terrain_study)
        write_tsv(args.output / 'scenes.tsv', scenes)
        print('scenes.tsv', len(scenes)-1, 'terrain-only rows')
        return
    assets, counts = asset_rows(native)
    terrain = terrain_rows(native)
    flora = flora_rows(native)
    scenes = append_terrain_study(scene_rows(modules), args.terrain_study)
    for name, rows in (('assets.tsv', assets), ('terrain.tsv', terrain), ('flora.tsv', flora), ('scenes.tsv', scenes)):
        write_tsv(args.output / name, rows)
        print(name, len(rows)-1, 'rows')
    for name in sorted(counts):
        if name.startswith(('culture-', 'castle-', 'clutter-', 'nature-')):
            print(name, counts[name])


if __name__ == '__main__':
    main()
