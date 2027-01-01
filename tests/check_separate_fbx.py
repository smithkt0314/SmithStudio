import bpy, json, sys, pathlib
root=pathlib.Path(sys.argv[sys.argv.index('--')+1])
files=sorted(root.rglob('*.fbx'))
assert len(files)==3, files
for file in files:
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=str(file))
    roots=[o for o in bpy.context.scene.objects if o.parent is None]
    assert roots and all(abs(v-1)<1e-5 for o in roots for v in o.scale), file
    assert len([o for o in bpy.context.scene.objects if o.type=='MESH'])==6, file
    # FBX animations contain one action per armature and per animated morph mesh.
    actions=list(bpy.data.actions)
    names={a.name for a in actions}
    if file.parent.name=='Animations':
        clip=file.stem.rsplit('_',1)[0]
        assert actions and all(('|'+clip+'|') in name or name.endswith('|'+clip) for name in names), (file, names)
    else:
        assert not actions, (file, names)
    print('PASS_SEPARATE_FBX '+json.dumps({'file':str(file), 'actions':[a.name for a in actions], 'root_scales':[list(o.scale) for o in roots]}))
