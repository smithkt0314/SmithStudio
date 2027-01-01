import bpy, json, sys
from mathutils import Vector

args=sys.argv[sys.argv.index('--')+1:]
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=args[0],use_custom_normals=True)
roots=[o for o in bpy.context.scene.objects if o.parent is None]
meshes=[o for o in bpy.context.scene.objects if o.type=='MESH']
points=[o.matrix_world @ Vector(c) for o in meshes for c in o.bound_box]
result={'file':args[0], 'roots':[{'name':o.name,'scale':list(o.scale)} for o in roots],
        'mesh_count':len(meshes), 'height':max(p.z for p in points)-min(p.z for p in points)}
print('FBX_UNIT_CHECK '+json.dumps(result))
if len(args)>1 and args[1]=='assert':
    assert roots and all(abs(v-1)<1e-5 for o in roots for v in o.scale),result
    assert .5<result['height']<5,result
