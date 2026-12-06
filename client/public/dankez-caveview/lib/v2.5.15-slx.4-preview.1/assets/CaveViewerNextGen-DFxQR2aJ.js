import{r as s,j as n}from"./vendor-react-CpJAkXKM.js";import{u as G,b as le,C as ue,T as ce,G as de,a as pe,O as fe}from"./vendor-r3f-BbBgioK-.js";import{aj as me,M as he,j as _,o as Q,ab as O,X as $,D as J,ak as ee,J as ge,V as R,a6 as Ce,a8 as ve,y as X,Q as te,E as xe,e as ye,O as be}from"./vendor-three-Dmd_o80e.js";import{D as we,P as Ee,h as Se,c as Me,d as je,b as ze,e as Pe,E as De,a as Te,S as ke,M as Le,f as Ne,T as Ae,g as He,C as Fe,t as Y,k as Ve,l as Ie,m as K}from"./ProjectionController-CYBmkV7G.js";import{a as Re,h as Be,D as oe,b as ne,c as We,d as Oe,k as Ze,e as Ue}from"./viewer-Apwk9U5X.js";import"./vendor-geo-D25QrBTX.js";const re=`
#include <clipping_planes_pars_vertex>

attribute vec3 color;
attribute float intensity;
attribute float relHeight; // NEW

varying vec3 vColor;
varying float vIntensity;
varying vec3 vNormal;
varying vec3 vModelNormal; // NEW (model space normála pre segmenter)
varying vec3 vViewPosition;
varying float vWorldZ;
varying float vRelHeight; // NEW

uniform float pointSize;

void main() {
    vColor = color;
    vIntensity = intensity;
    vRelHeight = relHeight; // NEW
    vWorldZ = position.y; // In v2, Y is altitude
    vModelNormal = length(normal) > 0.001 ? normal : vec3(0.0); // NEW
    
    // Transform normal to view space (pre headlight lighting)
    vec3 rawViewNormal = normalMatrix * normal;
    vNormal = length(rawViewNormal) > 0.001 ? normalize(rawViewNormal) : vec3(0.0);

    vec4 mvPosition = modelViewMatrix * vec4(position, 1.0);
    gl_Position = projectionMatrix * mvPosition;

    // Point size attenuation
    gl_PointSize = pointSize * (300.0 / -mvPosition.z);
    gl_PointSize = clamp(gl_PointSize, 1.0, 32.0);

    vViewPosition = - mvPosition.xyz;
    #include <clipping_planes_vertex>
}
`,ie=`
#include <clipping_planes_pars_fragment>

varying vec3 vColor;
varying float vIntensity;
varying vec3 vNormal;
varying vec3 vModelNormal; // NEW (model space normála)
varying vec3 vViewPosition;
varying float vWorldZ;
varying float vRelHeight; // NEW

uniform float brightness;
uniform float plasticity;
uniform int colorMode; // 0: original, 1: elevation, 2: natural
uniform vec3 customColor;
uniform vec3 highlightColor;
uniform float minZ;
uniform float maxZ;
uniform int uHasUsableVertexColors;
uniform int pointShape; // 0 square, 1 sphere, 2 rounded diamond, 3 hex, 4 surfel
uniform int uEnableEDL;
uniform float uEdlStrength;

// Real-time GPU segmenter uniforms
uniform int uViewMode; // 0: All, 1: Floor, 2: Ceiling, 3: Contour Floor, 4: Heatmap Floor
uniform float uHeightThreshold; // threshold for relHeight (0.0 to 1.0)
uniform float uAngleThreshold;  // threshold for normal.y (0.0 to 1.0)

float getPointShapeAlpha(vec2 coord) {
    if (pointShape == 0) {
        return 1.0;
    }

    if (pointShape == 1) {
        float circleDist = dot(coord, coord);
        return 1.0 - smoothstep(0.92, 1.0, circleDist);
    }

    if (pointShape == 2) {
        vec2 diamondCoord = vec2(
            coord.x * 0.82 + coord.y * 0.32,
            -coord.x * 0.32 + coord.y * 0.82
        );
        float diamondDist = abs(diamondCoord.x) + abs(diamondCoord.y);
        return 1.0 - smoothstep(0.92, 1.02, diamondDist);
    }

    if (pointShape == 3) {
        vec2 hexCoord = abs(coord);
        float hexDist = max(hexCoord.x * 0.8660254 + hexCoord.y * 0.5, hexCoord.y);
        return 1.0 - smoothstep(0.88, 0.98, hexDist);
    }

    if (pointShape == 4) {
        // Surfel (Continuous disk splatting with smooth border)
        float circleDist = dot(coord, coord);
        if (circleDist > 1.0) return 0.0;
        return 1.0 - smoothstep(0.75, 1.0, circleDist);
    }

    return 1.0;
}

float getPointEdgeFactor(vec2 coord) {
    if (pointShape == 0) {
        // Square border (crisp dark edge frame)
        float sq = max(abs(coord.x), abs(coord.y));
        return smoothstep(0.65, 0.94, sq);
    }
    if (pointShape == 1) {
        // Sphere/Circle border (crisp dark ring)
        float d = dot(coord, coord);
        return smoothstep(0.48, 0.92, d);
    }
    if (pointShape == 2) {
        // Diamond border
        vec2 diamondCoord = vec2(
            coord.x * 0.82 + coord.y * 0.32,
            -coord.x * 0.32 + coord.y * 0.82
        );
        float d = abs(diamondCoord.x) + abs(diamondCoord.y);
        return smoothstep(0.62, 0.93, d);
    }
    if (pointShape == 3) {
        // Hexagon border
        vec2 hexCoord = abs(coord);
        float d = max(hexCoord.x * 0.8660254 + hexCoord.y * 0.5, hexCoord.y);
        return smoothstep(0.62, 0.92, d);
    }
    if (pointShape == 4) {
        // Surfel disk edge ring
        float d = dot(coord, coord);
        return smoothstep(0.45, 0.88, d);
    }
    return 0.0;
}

vec3 getElevationColor(float z) {
    float t = clamp((z - minZ) / (maxZ - minZ), 0.0, 1.0);
    
    // Gradient stops (Blue -> Cyan -> Green -> Yellow -> Red)
    vec3 c0 = vec3(0.08, 0.18, 0.65);
    vec3 c1 = vec3(0.10, 0.48, 0.85);
    vec3 c2 = vec3(0.12, 0.78, 0.72);
    vec3 c3 = vec3(0.18, 0.87, 0.38);
    vec3 c4 = vec3(0.80, 0.94, 0.10);
    vec3 c5 = vec3(0.97, 0.60, 0.05);
    vec3 c6 = vec3(0.88, 0.10, 0.10);
    
    if (t < 0.18) return mix(c0, c1, t / 0.18);
    if (t < 0.35) return mix(c1, c2, (t - 0.18) / (0.35 - 0.18));
    if (t < 0.50) return mix(c2, c3, (t - 0.35) / (0.50 - 0.35));
    if (t < 0.65) return mix(c3, c4, (t - 0.50) / (0.65 - 0.50));
    if (t < 0.80) return mix(c4, c5, (t - 0.65) / (0.80 - 0.65));
    return mix(c5, c6, (t - 0.80) / (1.0 - 0.80));
}

void main() {
    vec2 spriteCoord = gl_PointCoord * 2.0 - 1.0;
    float shapeAlpha = getPointShapeAlpha(spriteCoord);
    if (shapeAlpha <= 0.02) discard;

    // 0. Manual Clipping with Highlight Logic
    float minClipDist = 10000.0;
    bool hasClip = false;

    #if NUM_CLIPPING_PLANES > 0
    for ( int i = 0; i < NUM_CLIPPING_PLANES; i ++ ) {
        vec4 plane = clippingPlanes[ i ];
        // Standard Three.js distance calculation in view space
        float dist = dot(vViewPosition, plane.xyz) - plane.w;
        
        if ( dist > 0.0 ) discard; // Standard clipping discard
        
        minClipDist = min(minClipDist, abs(dist));
        hasClip = true;
    }
    #endif

    // ─── Speleo Segmenter: Mold Parting Line Logic (GPU) ─────────────────────
    // Zistíme, či LiDAR model má vypočítané normály. 
    bool hasNormals = (length(vModelNormal) > 0.1);
    vec3 mNormal = hasNormals ? normalize(vModelNormal) : vec3(0.0);

    // Podlaha: body ležiace pod deliacou rovinou (uHeightThreshold)
    // Sklon nahor (mNormal.y > uAngleThreshold) odstraňuje strmé steny.
    bool isFloor = (vRelHeight < uHeightThreshold) && (!hasNormals || mNormal.y > uAngleThreshold);
    
    // Strop: body ležiace nad deliacou rovinou (uHeightThreshold)
    // Sklon nadol (mNormal.y < -uAngleThreshold) odstraňuje strmé steny.
    bool isCeiling = (vRelHeight > uHeightThreshold) && (!hasNormals || mNormal.y < -uAngleThreshold);

    if (uViewMode == 1) { // Floor only
        if (!isFloor) discard;
    } else if (uViewMode == 2) { // Ceiling only
        if (!isCeiling) discard;
    } else if (uViewMode == 3 || uViewMode == 4) { // Contour/Heatmap floor modes
        if (!isFloor) discard;
    }

    // 1. Base color selection
    vec3 baseColor;
    if (uViewMode == 4) {
        // Heatmap floor: height elevation coloring
        baseColor = getElevationColor(vWorldZ);
    } else if (uViewMode == 3) {
        // Contour floor: Draw elegant 1m contours on dark slate floor
        vec3 terrainColor = vec3(0.15, 0.20, 0.25); // Slate background
        
        float fractZ = fract(vWorldZ + 0.5) - 0.5;
        float distToContour = abs(fractZ);
        float contourWidth = 0.03; // sharp 3cm lines
        
        // Anti-aliased lines using smoothstep
        float contourIntensity = 1.0 - smoothstep(0.0, contourWidth, distToContour);
        
        // Highlight every 5th meter contour
        float isIndexContour = 1.0 - smoothstep(0.0, contourWidth * 1.5, abs(fract(vWorldZ / 5.0 + 0.5) - 0.5) * 5.0);
        
        vec3 mainContourCol = vec3(0.95, 0.75, 0.15); // Golden main contours
        vec3 subContourCol = vec3(0.65, 0.70, 0.75);  // Light silver sub-contours
        vec3 finalContourColor = mix(subContourCol, mainContourCol, isIndexContour);
        
        baseColor = mix(terrainColor, finalContourColor, contourIntensity);
    } else if (colorMode == 1) {
        baseColor = getElevationColor(vWorldZ);
    } else if (colorMode == 2) {
        baseColor = customColor; 
    } else {
        // Original mode: trust vertex colors only when the source declared real color data.
        if (uHasUsableVertexColors == 1) {
            baseColor = vColor;
        } else {
            baseColor = customColor;
        }
    }
    
    // 2. Lighting calculation (Headlight effect)
    vec3 lightDir = normalize(vec3(0.2, 0.2, 1.0));
    float dotNL = dot(vNormal, lightDir);
    float spriteShade = 1.0;
    float spriteDiffuse = 0.5;
    if (pointShape == 1) {
        float spriteDist = dot(spriteCoord, spriteCoord);
        float spriteDepth = sqrt(max(0.0, 1.0 - spriteDist));
        spriteShade = mix(0.72, 1.12, spriteDepth);
        vec3 pointSpriteNormal = normalize(vec3(spriteCoord.x * 0.45, -spriteCoord.y * 0.45, spriteDepth));
        spriteDiffuse = max(dot(pointSpriteNormal, lightDir), 0.0);
    }
    float diffuse = (length(vNormal) > 0.01) ? max(dotNL, 0.0) : spriteDiffuse;
    
    // 3. Intensity influence
    float baseIntensityEffect = 0.4 + vIntensity * 0.6;
    float brightIntensity = mix(1.0, baseIntensityEffect, plasticity);
    
    // 4. Final Shading
    float ambient = 0.4;
    float light = (ambient + (diffuse * 0.6 * plasticity)) * brightness;
    
    vec3 finalColor = baseColor * light * brightIntensity * spriteShade;
    finalColor *= mix(0.94, 1.03, shapeAlpha);
    
    // 5. Gamma correction
    finalColor = pow(finalColor, vec3(0.8 / clamp(brightness, 0.5, 2.0)));

    // 6. Point Silhouette / EDL Outline Rim (instant thin crisp black edge around disks/squares)
    float edgeFactor = getPointEdgeFactor(spriteCoord);
    if (uEnableEDL == 1) {
        float borderDarken = 0.75 * clamp(uEdlStrength, 0.5, 2.0);
        finalColor = mix(finalColor, vec3(0.01, 0.01, 0.02), edgeFactor * borderDarken);
    }

    // 7. Highlight for Clipping Edges
    if (hasClip && minClipDist < 0.15) {
        float highlightStrength = 1.0 - (minClipDist / 0.15);
        finalColor = mix(finalColor, highlightColor, highlightStrength * 0.9);
    }

    gl_FragColor = vec4(finalColor, 1.0);
}
`,_e=({url:t,pointSize:e=1,brightness:d=1,plasticity:p=1,pointShape:b=oe,colorMode:D="original",customColor:f="#ffffff",highlightColor:v="#ff4444",minZ:C=-100,maxZ:z=100,clippingPlanes:m=[],viewMode:u="all",heightThreshold:T=.4,angleThreshold:A=.5,enableEDL:y=!1,edlStrength:x=1})=>{const[P,H]=s.useState(new Map),{camera:k,gl:I}=G(),F=s.useRef(null),i=s.useRef(new Map),c=s.useRef(new me),a=s.useRef(new he),h=D==="elevation"?1:D==="natural"?2:0,E=u==="floor"?1:u==="ceiling"?2:u==="contour"?3:u==="heatmap"?4:0,j=ne(b),w=s.useMemo(()=>new _(f),[f]),S=s.useMemo(()=>new _(v),[v]);return s.useEffect(()=>{let V=!0;const l=new AbortController,W=Re(I.domElement,"pointcloud");return F.current=W,W.onmessage=M=>{const g=M.data;if(g.type==="POINTCLOUD_CHUNK"&&g.points&&g.colors&&g.normals&&g.intensity&&g.relHeight&&g.bounds&&g.id){const r=new Q;r.setAttribute("position",new O(g.points,3)),r.setAttribute("color",new O(g.colors,3)),r.setAttribute("normal",new O(g.normals,3)),r.setAttribute("intensity",new O(g.intensity,1)),r.setAttribute("relHeight",new O(g.relHeight,1)),r.computeBoundingSphere();const o=new $({uniforms:{pointSize:{value:e},brightness:{value:d},plasticity:{value:p},pointShape:{value:j},colorMode:{value:h},customColor:{value:w},highlightColor:{value:S},minZ:{value:C},maxZ:{value:z},uHasUsableVertexColors:{value:Be(g.colors,g.vertexCount||0)?1:0},uViewMode:{value:E},uHeightThreshold:{value:T},uAngleThreshold:{value:A},uEnableEDL:{value:y?1:0},uEdlStrength:{value:x}},vertexShader:re,fragmentShader:ie,transparent:!1,depthWrite:!0,depthTest:!0,clipping:!0,clippingPlanes:m,side:J}),L=new ee(r,o);L.frustumCulled=!1;const N=new ge(new R(g.bounds.min.x,g.bounds.min.y,g.bounds.min.z),new R(g.bounds.max.x,g.bounds.max.y,g.bounds.max.z)),B={points:L,bounds:N};i.current.set(g.id,B),H(Z=>{const U=new Map(Z);return U.set(g.id,B),U})}},fetch(t,{signal:l.signal}).then(M=>M.arrayBuffer()).then(M=>{V&&W.postMessage({buffer:M},[M])}).catch(M=>{M&&typeof M=="object"&&"name"in M&&M.name==="AbortError"||console.error("Failed to fetch pointcloud:",M)}),()=>{V=!1,l.abort(),W.terminate(),i.current.forEach(M=>{M.points.geometry.dispose(),Array.isArray(M.points.material)?M.points.material.forEach(g=>g.dispose()):M.points.material.dispose()}),i.current.clear(),H(new Map)}},[t]),s.useEffect(()=>{P.forEach(V=>{const l=V.points.material;l.uniforms&&(l.uniforms.pointSize&&(l.uniforms.pointSize.value=e),l.uniforms.brightness&&(l.uniforms.brightness.value=d),l.uniforms.plasticity&&(l.uniforms.plasticity.value=p),l.uniforms.pointShape&&(l.uniforms.pointShape.value=j),l.uniforms.colorMode&&(l.uniforms.colorMode.value=h),l.uniforms.customColor&&(l.uniforms.customColor.value=w),l.uniforms.highlightColor&&(l.uniforms.highlightColor.value=S),l.uniforms.minZ&&(l.uniforms.minZ.value=C),l.uniforms.maxZ&&(l.uniforms.maxZ.value=z),l.uniforms.uViewMode&&(l.uniforms.uViewMode.value=E),l.uniforms.uHeightThreshold&&(l.uniforms.uHeightThreshold.value=T),l.uniforms.uAngleThreshold&&(l.uniforms.uAngleThreshold.value=A),l.uniforms.uEnableEDL&&(l.uniforms.uEnableEDL.value=y?1:0),l.uniforms.uEdlStrength&&(l.uniforms.uEdlStrength.value=x)),l.clippingPlanes=m,l.needsUpdate=!0})},[e,d,p,j,D,f,v,w,S,C,z,m,P,u,T,A,y,x]),le(()=>{const V=c.current,l=a.current;l.multiplyMatrices(k.projectionMatrix,k.matrixWorldInverse),V.setFromProjectionMatrix(l),P.forEach(W=>{W.points.visible=V.intersectsBox(W.bounds)})}),n.jsx("group",{children:Array.from(P.values()).map((V,l)=>n.jsx("primitive",{object:V.points},l))})};function Ge(t){const e=t.points,d=t.pointCount,p=new Float32Array(d);if(!e||d===0)return p;const D=1/Math.max(.2,Math.max(t.bounds.size.x,t.bounds.size.y,1)/280),f=new Map;for(let v=0;v<d;v++){const C=v*3,z=`${Math.floor(e[C]*D)},${Math.floor(e[C+1]*D)}`,m=e[C+2],u=f.get(z);u?(m<u.min&&(u.min=m),m>u.max&&(u.max=m)):f.set(z,{min:m,max:m})}for(let v=0;v<d;v++){const C=v*3,z=`${Math.floor(e[C]*D)},${Math.floor(e[C+1]*D)}`,m=f.get(z);if(!m){p[v]=0;continue}const u=(m.max-m.min)/2;p[v]=u>.02?(e[C+2]-(m.min+m.max)/2)/u:-1}return p}function qe(t){const e=t.pointCount;return!t.pointColors||t.pointColors.length<e*3?!1:We(t,e)}function Ye(t){const e=t.pointCount;return!(!t.pointNormals||t.pointNormals.length<e*3||t.hasPointNormals===!1)}const Xe=({cave:t,pointSize:e=1,brightness:d=1,plasticity:p=1,pointShape:b=oe,colorMode:D="original",customColor:f="#ffffff",highlightColor:v="#ff4444",minZ:C=-100,maxZ:z=100,clippingPlanes:m=[],viewMode:u="all",heightThreshold:T=.4,angleThreshold:A=.5,enableEDL:y=!1,edlStrength:x=1})=>{const P=D==="elevation"?1:D==="natural"?2:0,H=u==="floor"?1:u==="ceiling"?2:u==="contour"?3:u==="heatmap"?4:0,k=ne(b),I=s.useMemo(()=>new _(f),[f]),F=s.useMemo(()=>new _(v),[v]),i=s.useMemo(()=>qe(t),[t]),c=s.useMemo(()=>{const h=t.pointCount,E=t.points;if(!E||h===0)return null;const j=new Float32Array(h*3),w=new Float32Array(h*3),S=Ye(t)?new Float32Array(h*3):null,V=new Float32Array(h),l=Ge(t),W=i&&!!t.pointColors&&t.pointColors.length>=h*3,M=!!t.pointIntensity&&t.pointIntensity.length>=h;for(let r=0;r<h;r++){const o=r*3;j[o]=E[o],j[o+1]=E[o+2],j[o+2]=-E[o+1],W?(w[o]=t.pointColors[o],w[o+1]=t.pointColors[o+1],w[o+2]=t.pointColors[o+2]):(w[o]=0,w[o+1]=0,w[o+2]=0),S&&(S[o]=t.pointNormals[o],S[o+1]=t.pointNormals[o+2],S[o+2]=-t.pointNormals[o+1]),V[r]=M?t.pointIntensity[r]:1}const g=new Q;return g.setAttribute("position",new O(j,3)),g.setAttribute("color",new O(w,3)),S&&g.setAttribute("normal",new O(S,3)),g.setAttribute("intensity",new O(V,1)),g.setAttribute("relHeight",new O(l,1)),g.computeBoundingSphere(),g},[t,t.pointNormals,i]),a=s.useMemo(()=>new $({uniforms:{pointSize:{value:e},brightness:{value:d},plasticity:{value:p},pointShape:{value:k},colorMode:{value:P},customColor:{value:I},highlightColor:{value:F},minZ:{value:C},maxZ:{value:z},uHasUsableVertexColors:{value:i?1:0},uViewMode:{value:H},uHeightThreshold:{value:T},uAngleThreshold:{value:A},uEnableEDL:{value:y?1:0},uEdlStrength:{value:x}},vertexShader:re,fragmentShader:ie,transparent:!1,depthWrite:!0,depthTest:!0,clipping:!0,clippingPlanes:m,side:J}),[]);return s.useEffect(()=>{if(c)return()=>{c.dispose()}},[c]),s.useEffect(()=>()=>{a.dispose()},[a]),s.useEffect(()=>{a.uniforms.pointSize.value=e,a.uniforms.brightness.value=d,a.uniforms.plasticity.value=p,a.uniforms.pointShape.value=k,a.uniforms.colorMode.value=P,a.uniforms.customColor.value=I,a.uniforms.highlightColor.value=F,a.uniforms.minZ.value=C,a.uniforms.maxZ.value=z,a.uniforms.uHasUsableVertexColors.value=i?1:0,a.uniforms.uViewMode.value=H,a.uniforms.uHeightThreshold.value=T,a.uniforms.uAngleThreshold.value=A,a.uniforms.uEnableEDL.value=y?1:0,a.uniforms.uEdlStrength.value=x,a.clippingPlanes=m,a.needsUpdate=!0},[a,e,d,p,k,P,I,F,C,z,i,H,T,A,m,y,x]),c?n.jsx("points",{geometry:c,material:a,frustumCulled:!1}):null},Ke=null,Qe=({texture:t,color:e})=>{const{scene:d}=G();return s.useEffect(()=>{const p=d.background;return t?d.background=t:d.background=new _(e),()=>{d.background=p,t?.dispose()}},[d,t,e]),null},$e=({controlsRef:t,onUpdate:e})=>{const{camera:d,size:p}=G(),b=s.useRef(new R),D=s.useRef(new te),f=s.useRef(0),v=s.useRef(-999),C=s.useRef(-1);return s.useEffect(()=>{if(!e)return;const z=()=>{const u=performance.now();if(u-f.current<60)return;const T=d.position.distanceToSquared(b.current)>1e-4,A=d.quaternion.angleTo(D.current)>.001;if(!T&&!A)return;const y=t.current?.target||new R(0,0,0),x=d.position.distanceTo(y),P=y.x-d.position.x,H=y.z-d.position.z,k=Math.round((Math.atan2(P,-H)*(180/Math.PI)+360)%360),I=x<25?0:x<60?1:x<120?2:x<300?3:x<600?4:x<1200?5:x<3e3?6:7,F=Math.abs(k-v.current)>=1,i=I!==C.current,c=d.position.distanceToSquared(b.current)>.25;if(!F&&!i&&!c&&u-f.current<150)return;f.current=u,b.current.copy(d.position),D.current.copy(d.quaternion),v.current=k,C.current=I;const a=d;e({dist:x,fov:a.fov||55,width:p.width,height:p.height,aspect:a.aspect||p.width/Math.max(p.height,1),near:a.near||.1,far:a.far||1e4,position:d.position.toArray(),quaternion:d.quaternion.toArray(),target:y.toArray()})},m=setInterval(z,100);return z(),()=>clearInterval(m)},[d,t,e,p]),null},Je=({cave:t,trigger:e,offset:d})=>{const{camera:p,controls:b,size:D,invalidate:f}=G();return s.useEffect(()=>{const v=t.bounds,C=d?.x||0,z=d?.z||0,m=-(d?.y||0),u=v.center.x+C,T=v.center.z+z,A=-v.center.y+m,{fitDist:y,frustumHalf:x,aspect:P}=Ve(v,D,p.fov||55,"iso");p instanceof be?(p.left=-x*P,p.right=x*P,p.top=x,p.bottom=-x,p.zoom=1,p.position.set(u+y*.707,T+y*.577,A+y*.707),p.updateProjectionMatrix()):(p.position.set(u+y*.707,T+y*.577,A+y*.707),p.near=Math.max(.1,y*.001),p.far=Math.max(y*25,1e4),p.updateProjectionMatrix()),b&&b.target&&(b.target.set(u,T,A),b.update()),f()},[t,e,p,b,d,D,f]),null},et=({isMeasuringMode:t,controlsRef:e,fitTrigger:d,cave:p,offset:b,onStationClick:D,anomalies:f,activeAnomalyId:v})=>{const{camera:C,scene:z,raycaster:m,gl:u}=G(),T=s.useRef([]),A=s.useRef(null),y=s.useRef([]);s.useEffect(()=>()=>{y.current.forEach(i=>i.kill()),y.current=[]},[]);const x=s.useCallback(i=>{y.current=[...y.current.slice(-7),i]},[]),P=s.useCallback(i=>{const c=u.domElement.getBoundingClientRect();if(c.width===0||c.height===0)return null;const a=i.clientX-c.left,h=i.clientY-c.top;return a<0||h<0||a>c.width||h>c.height?null:new ye(a/c.width*2-1,-(h/c.height)*2+1)},[u]),H=s.useCallback((i,c)=>{e.current&&(T.current.push({pos:C.position.clone(),target:e.current.target.clone()}),T.current.length>20&&T.current.shift()),x(Y(C.position,{x:i.x,y:i.y,z:i.z},{duration:1.2,ease:Ie,onUpdate:()=>{e.current&&e.current.target.lerp(c,.1)},onComplete:()=>{e.current&&(e.current.target.copy(c),e.current.update())}}))},[C,e,x]);s.useEffect(()=>{if(!v||!f||!e.current)return;const i=f.find(l=>l.id===v);if(!i)return;const c=b?.x||0,a=b?.z||0,h=-(b?.y||0),E=i.pos.x+c,j=i.pos.z+a,w=-i.pos.y+h,S=new R(E,j,w),V=new R(E+15,j+10,w+15);H(V,S)},[v,f,b,H,e]);const k=s.useCallback(()=>{const i=T.current.pop();i&&e.current&&(x(Y(C.position,{x:i.pos.x,y:i.pos.y,z:i.pos.z},{duration:1,ease:K})),x(Y(e.current.target,{x:i.target.x,y:i.target.y,z:i.target.z},{duration:1,ease:K,onUpdate:()=>e.current?.update()})))},[C,e,x]),I=s.useCallback(i=>{if(t)return;const c=P(i);if(!c)return;m.setFromCamera(c,C),m.params.Points={threshold:.5};const a=m.intersectObjects(z.children,!0);if(a.length>0){const h=a[0].point,E=C.position.clone(),j=new R().subVectors(h,E).normalize(),w=E.distanceTo(h),S=Math.max(0,w-3),V=E.clone().add(j.multiplyScalar(S));H(V,h)}},[C,z,m,t,H,P]),F=s.useCallback(i=>{if(A.current?.dragged||i.button!==0)return;const c=P(i);if(!c)return;m.setFromCamera(c,C),m.params.Points={threshold:.2};const h=m.intersectObjects(z.children,!0).find(E=>{let j=E.object;for(;j;){if(!j.visible)return!1;if(j.userData.measurementSource)return!0;j=j.parent}return!1});if(h){const E=h.object instanceof ee&&h.index!==void 0?new R().fromBufferAttribute(h.object.geometry.getAttribute("position"),h.index).applyMatrix4(h.object.matrixWorld):h.point;D?.(-1,i.clientX,i.clientY,i.ctrlKey||i.metaKey,Oe(E,b))}},[C,z,m,t,D,P,b]);return s.useEffect(()=>{const i=w=>{A.current={x:w.clientX,y:w.clientY,dragged:!1}},c=w=>{const S=A.current;S&&Math.hypot(w.clientX-S.x,w.clientY-S.y)>5&&(S.dragged=!0)};u.domElement.addEventListener("pointerdown",i),u.domElement.addEventListener("pointermove",c),u.domElement.addEventListener("dblclick",I),u.domElement.addEventListener("click",F);const a=w=>{const S=w;(S.metaKey||S.ctrlKey)&&S.key==="z"&&k()},h=Ze(u.domElement),E=Ue(u.domElement);h.addEventListener("keydown",a);const j=()=>k();return E.addEventListener("cave-navigation-undo",j),()=>{u.domElement.removeEventListener("pointerdown",i),u.domElement.removeEventListener("pointermove",c),u.domElement.removeEventListener("dblclick",I),u.domElement.removeEventListener("click",F),h.removeEventListener("keydown",a),E.removeEventListener("cave-navigation-undo",j)}},[I,F,k,u]),null},at=({cave:t,options:e,onStationClick:d,onCameraUpdate:p,onStatusChange:b,fitTrigger:D,selectedStations:f,activeProfilePoints:v,isMeasuringMode:C,manualConnection:z,anomalies:m,activeAnomalyId:u,onSurfaceOffsetChange:T,lang:A="sk",preserveDrawingBuffer:y=!0,onContextLost:x})=>{const[P,H]=s.useState(!1),[k,I]=s.useState(!0),F=s.useRef(null),i=s.useRef(null),c=s.useRef(null),a=s.useMemo(()=>{const r=t.segments?.length||0,o=t.stations?.length||0,L=t.pointCount||0,N=t.scraps?.length||0;return r>800||o>800||L>1e5||N>80},[t]),h=s.useRef(null),E=s.useRef(null);s.useEffect(()=>{if(!E.current||!F.current)return;const r=F.current,o=E.current,L=N=>{r.enabled=!N.value};return o.addEventListener("dragging-changed",L),()=>{o.removeEventListener("dragging-changed",L)}},[e.terrainCalibrationMode]);const j=s.useCallback(()=>{if(h.current&&T){const r=h.current.position;T({x:Number(r.x.toFixed(2)),y:Number((-r.z).toFixed(2)),z:Number(r.y.toFixed(2))})}},[T]),w=()=>{H(!0),I(!1),c.current&&(clearTimeout(c.current),c.current=null)},S=()=>{H(!1),c.current&&clearTimeout(c.current),c.current=setTimeout(()=>{I(!0)},180)},V=s.useCallback(()=>{P||H(!0),k&&I(!1),i.current&&clearTimeout(i.current),i.current=setTimeout(()=>{H(!1),i.current=null},400),c.current&&clearTimeout(c.current),c.current=setTimeout(()=>{I(!0)},180)},[P,k]);s.useEffect(()=>()=>{i.current&&clearTimeout(i.current),c.current&&clearTimeout(c.current)},[]);const l=Math.sqrt(t.bounds.size.x**2+t.bounds.size.y**2+t.bounds.size.z**2);s.useMemo(()=>{const r=t.stationLabels.filter(o=>o.gps&&o.gps.lat&&o.gps.lon);if(r.length>0){const o=r.reduce((N,B)=>N+B.gps.lat,0)/r.length,L=r.reduce((N,B)=>N+B.gps.lon,0)/r.length;return{lat:o,lng:L}}return null},[t.stationLabels]);const W=s.useMemo(()=>{if(!e.colorBackground2)return null;const r=document.createElement("canvas");r.width=2,r.height=512;const o=r.getContext("2d");if(!o)return null;const L=o.createLinearGradient(0,0,0,512);L.addColorStop(0,e.colorBackground),L.addColorStop(1,e.colorBackground2),o.fillStyle=L,o.fillRect(0,0,2,512);const N=new Ce(r);return N.colorSpace=ve,N},[e.colorBackground,e.colorBackground2]),M=s.useMemo(()=>{const r=[];if(e.showClipping&&r.push(new X(new R(0,-1,0),e.clippingHeight-t.centerOffset.z)),e.showProfileClipping&&v&&v.length===2){const o=v[0],L=v[1],N=new R(o.origX-(o.centerX||0),0,-(o.origY-(o.centerY||0))),B=new R(L.origX-(o.centerX||0),0,-(L.origY-(o.centerY||0))),Z=new R().subVectors(B,N).normalize();if(Z.lengthSq()>1e-4){const U=new R(-Z.z,0,Z.x);e.profileClipFlip&&U.multiplyScalar(-1),r.push(new X(U,-U.dot(N)-e.profileClipOffset))}}return r},[e.showClipping,e.clippingHeight,e.showProfileClipping,e.profileClipFlip,e.profileClipOffset,v,t.centerOffset.z]),g=s.useMemo(()=>e.excludeModelFromClipping?[]:M,[e.excludeModelFromClipping,M]);return n.jsxs(ue,{id:"nextgen-cave-canvas",style:{isolation:"isolate"},resize:{scroll:!1},frameloop:e.autoRotate||P||!k?"always":"demand",dpr:a?1:typeof window<"u"&&window.devicePixelRatio>1.5?1.5:1,gl:{antialias:!a,alpha:!1,preserveDrawingBuffer:y,powerPreference:"high-performance",localClippingEnabled:!0},camera:{fov:55,near:.1,far:Math.max(l*20,1e4)},children:[n.jsx(we,{onContextLost:x}),n.jsx(Qe,{texture:W,color:e.colorBackground}),n.jsx(Ee,{projection:e.cameraProjection??"perspective",cave:t,controlsRef:F}),n.jsx(et,{isMeasuringMode:C,controlsRef:F,cave:t,offset:e.caveCalibrationOffset,onStationClick:d,anomalies:m,activeAnomalyId:u}),n.jsx("ambientLight",{intensity:.32}),n.jsx("hemisphereLight",{color:"#ffffff",groundColor:"#334155",intensity:.42}),n.jsx("directionalLight",{position:[4,6,3],intensity:1.15,color:"#ffffff",castShadow:!1}),n.jsx("directionalLight",{position:[-5,2,-4],intensity:.4,color:"#e2e8f0"}),n.jsx("directionalLight",{position:[-4,5,6],intensity:.6,color:"#bae6fd"}),n.jsx("directionalLight",{position:[0,-3,2],intensity:.18,color:"#fef3c7"}),(e.enableEDL??!0)&&n.jsx(Se,{strength:e.edlStrength||1,radius:e.edlRadius||1}),n.jsxs("group",{position:[e.caveCalibrationOffset?.x||0,e.caveCalibrationOffset?.z||0,-(e.caveCalibrationOffset?.y||0)],children:[n.jsx(Me,{cave:t,options:e}),n.jsx(je,{cave:t,options:e,onStationClick:d}),n.jsx(ze,{cave:t,options:e,showSplay:e.showSplay,showAltitude:e.traverseAltitude,clippingPlanes:M,isMoving:!k,isLargeModel:a}),n.jsx("group",{visible:k,children:n.jsx(Pe,{cave:t,options:e,showNames:e.showStationNames,showAltitudes:e.showStationAlt})}),n.jsx("group",{visible:k||!a,children:n.jsx(De,{cave:t,options:e})}),e.enableSplayWalls&&n.jsx(Te,{cave:t,options:e,showAltitude:e.splayAltitude??!0,clippingPlanes:g,isMoving:!k,onStatusChange:b}),(e.showScraps||e.accurateScraps||e.scrapsWireframe)&&t.scraps?.length>0&&n.jsx(ke,{cave:t,options:e,opacity:e.scrapsOpacity,showSolid:e.showScraps&&(t.pointCount===0?e.scrapsSolid:e.smoothScraps||e.accurateScraps),showWire:e.scrapsWireframe,showAltitude:e.scrapsAltitude,smooth:e.smoothScraps&&!e.accurateScraps,showRender:e.showRenderCave,caveTexture:e.caveTexture,renderOpacity:e.renderOpacity,isMoving:P,isFullyIdle:k,clippingPlanes:M,onProcessingStart:b?r=>b({msg:r,type:"progress"}):void 0,onProcessingEnd:b?()=>b(null):void 0}),C&&n.jsx(Le,{stations:f??[]}),!C&&f&&f.length===2&&n.jsx(Ne,{p1:f[0].pos,p2:f[1].pos}),f&&f.length===3&&n.jsx(Ae,{p1:f[0].pos,p2:f[1].pos,p3:f[2].pos}),f&&f.length===1&&f[0].distToSurf!==null&&f[0].surfaceZ!==null&&n.jsx(He,{station:f[0],lang:A}),e.placedCaver&&n.jsx(Fe,{pos:e.placedCaver.pos,pose:e.placedCaver.pose,clippingPlanes:M}),n.jsxs("group",{visible:e.showScraps,userData:{measurementSource:!0},children:[t.pointCloudUrl&&n.jsx(_e,{url:t.pointCloudUrl,pointSize:e.pointCloudSize||1,brightness:e.pointCloudBrightness||1,plasticity:e.pointCloudPlasticity||1,pointShape:e.pointCloudShape||"diamond",colorMode:e.pointCloudColorMode||"original",customColor:e.pointCloudCustomColor||"#b3a694",highlightColor:e.colorClippingEdges||"#ff4444",minZ:t.bounds.min.z,maxZ:t.bounds.max.z,clippingPlanes:g,viewMode:e.pointCloudViewMode||"all",heightThreshold:e.pointCloudHeightThreshold??.4,angleThreshold:e.pointCloudAngleThreshold??.5,enableEDL:e.enableEDL!==!1,edlStrength:e.edlStrength||1}),!t.pointCloudUrl&&t.points&&t.pointCount>0&&n.jsx(Xe,{cave:t,pointSize:e.pointCloudSize||1,brightness:e.pointCloudBrightness||1,plasticity:e.pointCloudPlasticity||1,pointShape:e.pointCloudShape||"diamond",colorMode:e.pointCloudColorMode||"original",customColor:e.pointCloudCustomColor||"#b3a694",highlightColor:e.colorClippingEdges||"#ff4444",minZ:t.bounds.min.z,maxZ:t.bounds.max.z,clippingPlanes:g,viewMode:e.pointCloudViewMode||"all",heightThreshold:e.pointCloudHeightThreshold??.4,angleThreshold:e.pointCloudAngleThreshold??.5,enableEDL:e.enableEDL!==!1,edlStrength:e.edlStrength||1})]}),m&&m.map(r=>{const o=u===r.id,L=r.pos.x,N=r.pos.z,B=-r.pos.y;if(r.type==="chimney")return n.jsxs("group",{position:[L,N,B],children:[n.jsxs("mesh",{children:[n.jsx("coneGeometry",{args:[.4,r.size,8]}),n.jsx("meshBasicMaterial",{color:o?"#f43f5e":"#f97316",transparent:!0,opacity:o?.6:.3,wireframe:!o})]}),n.jsx("pointLight",{color:"#f97316",intensity:o?2:.5,distance:8})]},r.id);if(r.type==="window")return n.jsxs("group",{position:[L,N,B],children:[n.jsxs("mesh",{children:[n.jsx("sphereGeometry",{args:[.6,16,16]}),n.jsx("meshBasicMaterial",{color:o?"#06b6d4":"#0284c7",transparent:!0,opacity:o?.6:.3,wireframe:!o})]}),n.jsx("pointLight",{color:"#0284c7",intensity:o?2:.5,distance:6})]},r.id);if(r.type==="dome")return n.jsxs("group",{position:[L,N,B],children:[n.jsxs("mesh",{children:[n.jsx("sphereGeometry",{args:[.8,16,16]}),n.jsx("meshBasicMaterial",{color:o?"#a855f7":"#8b5cf6",transparent:!0,opacity:o?.6:.3,wireframe:!o})]}),n.jsx("pointLight",{color:"#8b5cf6",intensity:o?2:.5,distance:8})]},r.id);if(r.type==="fracture"){let Z=[0,0,0];if(r.normal){const U=new R(r.normal.x,r.normal.z,-r.normal.y),se=new R(0,1,0),ae=new te().setFromUnitVectors(se,U),q=new xe().setFromQuaternion(ae);Z=[q.x,q.y,q.z]}return n.jsxs("group",{position:[L,N,B],children:[n.jsxs("mesh",{rotation:Z,children:[n.jsx("boxGeometry",{args:[r.size,.05,r.size]}),n.jsx("meshBasicMaterial",{color:o?"#ec4899":"#d946ef",transparent:!0,opacity:o?.7:.4,wireframe:!o})]}),n.jsx("pointLight",{color:"#d946ef",intensity:o?2:.5,distance:8})]},r.id)}return null}),Ke,e.terrainCalibrationMode&&e.showMapboxTerrain&&h.current&&n.jsx(ce,{ref:E,object:h.current,mode:"translate",onChange:j})]}),n.jsx(Je,{cave:t,trigger:D,offset:e.caveCalibrationOffset}),n.jsx(de,{alignment:"bottom-right",margin:[60,60],children:n.jsx(pe,{axisColors:["#ef4444","#84cc16","#3b82f6"],labelColor:"white",labels:["V","H","J"]})}),n.jsx(fe,{ref:F,makeDefault:!0,enableDamping:!a,dampingFactor:a?.2:.05,onStart:w,onEnd:S,onChange:V}),n.jsx($e,{controlsRef:F,onUpdate:p})]})};export{at as default};
